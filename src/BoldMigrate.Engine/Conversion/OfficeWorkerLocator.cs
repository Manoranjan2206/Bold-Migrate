using BoldMigrate.Core.Enums;

namespace BoldMigrate.Engine.Conversion;

/// <summary>
/// Resolved locations of the out-of-process Office converter worker executables.
/// </summary>
public sealed record OfficeWorkerPaths(
    string? WordExePath,
    string? PptExePath,
    string WorkerDirectory,
    string DiscoverySource)
{
    public bool HasAnyWorker => !string.IsNullOrEmpty(WordExePath) || !string.IsNullOrEmpty(PptExePath);
}

/// <summary>
/// Locates the out-of-process net10.0 Word and PowerPoint converter worker executables.
/// Mirrors <see cref="CrystalWorkerLocator"/> so deployment layout stays consistent across
/// every converter Bold Migrate shells out to.
/// </summary>
public class OfficeWorkerLocator
{
    public const string WorkerDirEnvVar = "BOLDMIGRATE_OFFICE_WORKER_DIR";
    public const string WordExecutableName = "BoldMigrate.Workers.Word.exe";
    public const string PptExecutableName = "BoldMigrate.Workers.Ppt.exe";
    private const string WordHostName = "BoldMigrate.Workers.Word";
    private const string PptHostName = "BoldMigrate.Workers.Ppt";
    private const string WordDllName = "BoldMigrate.Workers.Word.dll";
    private const string PptDllName = "BoldMigrate.Workers.Ppt.dll";

    private readonly string? _explicitWorkerDirectory;

    public OfficeWorkerLocator(string? explicitWorkerDirectory = null)
    {
        _explicitWorkerDirectory = explicitWorkerDirectory;
    }

    public virtual OfficeWorkerPaths? Locate()
    {
        string? wordExe = null;
        string? pptExe = null;
        string? directory = null;
        string? source = null;

        foreach (var (dir, discoverySource) in EnumerateCandidateDirectories())
        {
            if (string.IsNullOrWhiteSpace(dir) || !Directory.Exists(dir))
            {
                continue;
            }

            if (wordExe == null)
            {
                var candidate = ProbeWorkerExecutable(dir, WordExecutableName, WordHostName, WordDllName);
                if (candidate != null)
                {
                    wordExe = candidate;
                    directory ??= Path.GetFullPath(dir);
                    source ??= discoverySource;
                }
            }

            if (pptExe == null)
            {
                var candidate = ProbeWorkerExecutable(dir, PptExecutableName, PptHostName, PptDllName);
                if (candidate != null)
                {
                    pptExe = candidate;
                    directory ??= Path.GetFullPath(dir);
                    source ??= discoverySource;
                }
            }

            if (wordExe != null && pptExe != null)
            {
                break;
            }
        }

        if (wordExe == null && pptExe == null)
        {
            return null;
        }

        return new OfficeWorkerPaths(wordExe, pptExe, directory ?? AppContext.BaseDirectory, source ?? "Unknown");
    }

    /// <summary>
    /// Picks the worker executable that converts the given source kind.
    /// </summary>
    public static string? ResolveExecutable(OfficeWorkerPaths? paths, SourceKind sourceKind) => sourceKind switch
    {
        SourceKind.WordUpload => paths?.WordExePath,
        SourceKind.PowerPointUpload => paths?.PptExePath,
        _ => null
    };

    private static string? ProbeWorkerExecutable(string dir, string exeName, string hostName, string dllName)
    {
        string[] candidates = OperatingSystem.IsWindows()
            ? [exeName, hostName, dllName]
            : [hostName, exeName, dllName];

        foreach (var name in candidates)
        {
            var full = Path.Combine(dir, name);
            if (File.Exists(full))
            {
                return full;
            }
        }

        return null;
    }

    private IEnumerable<(string Directory, string Source)> EnumerateCandidateDirectories()
    {
        if (!string.IsNullOrWhiteSpace(_explicitWorkerDirectory))
        {
            foreach (var dir in ExpandOfficeWorkerLayout(_explicitWorkerDirectory))
            {
                yield return (dir, "ExplicitOverride");
            }
            yield break;
        }

        var envDir = Environment.GetEnvironmentVariable(WorkerDirEnvVar);
        if (!string.IsNullOrWhiteSpace(envDir))
        {
            foreach (var dir in ExpandOfficeWorkerLayout(envDir.Trim()))
            {
                yield return (dir, $"Env:{WorkerDirEnvVar}");
            }
        }

        var appBaseWorkers = Path.Combine(AppContext.BaseDirectory, "office-workers");
        foreach (var dir in ExpandOfficeWorkerLayout(appBaseWorkers))
        {
            yield return (dir, "AppBase/office-workers");
        }
        yield return (AppContext.BaseDirectory, "AppBase");

        var searchRoots = new[] { AppContext.BaseDirectory, Directory.GetCurrentDirectory() }
            .Where(d => !string.IsNullOrWhiteSpace(d))
            .Distinct(StringComparer.OrdinalIgnoreCase);

        foreach (var start in searchRoots)
        {
            var curr = start;
            for (var depth = 0; depth < 7; depth++)
            {
                foreach (var (config, label) in GetRepoConfigurations())
                {
                    foreach (var project in new[] { "BoldMigrate.Workers.Word", "BoldMigrate.Workers.Ppt" })
                    {
                        var binDir = Path.Combine(curr, "src", project, "bin", config);
                        yield return (binDir, label);
                        yield return (Path.Combine(binDir, "net10.0"), label);
                    }
                }

                var parent = Directory.GetParent(curr);
                if (parent == null) break;
                curr = parent.FullName;
            }
        }
    }

    private static IEnumerable<string> ExpandOfficeWorkerLayout(string rootDir)
    {
        yield return Path.Combine(rootDir, "word");
        yield return Path.Combine(rootDir, "ppt");
        yield return rootDir;
    }

    private static IEnumerable<(string Config, string Source)> GetRepoConfigurations()
    {
#if DEBUG
        yield return ("Debug", "Repo:Debug");
        yield return ("Release", "Repo:Release");
#else
        yield return ("Release", "Repo:Release");
        yield return ("Debug", "Repo:Debug");
#endif
    }
}
