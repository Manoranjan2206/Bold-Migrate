using BoldMigrate.Core.Enums;

namespace BoldMigrate.Engine.Conversion;

/// <summary>
/// Resolved locations of the isolated Office converter plugin assemblies.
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
/// Locates the isolated <c>net10.0</c> Word and PowerPoint converter plugin assemblies
/// (<c>BoldMigrate.Workers.Word.dll</c> and <c>BoldMigrate.Workers.Ppt.dll</c>) loaded
/// in-process via <see cref="OfficePluginLoadContext"/>.
/// </summary>
public class OfficeWorkerLocator
{
    public const string WorkerDirEnvVar = "BOLDMIGRATE_OFFICE_WORKER_DIR";
    public const string WordExecutableName = "BoldMigrate.Workers.Word.dll";
    public const string PptExecutableName = "BoldMigrate.Workers.Ppt.dll";

    private readonly string? _explicitWorkerDirectory;

    public OfficeWorkerLocator(string? explicitWorkerDirectory = null)
    {
        _explicitWorkerDirectory = explicitWorkerDirectory;
    }

    public virtual OfficeWorkerPaths? Locate()
    {
        string? wordPlugin = null;
        string? pptPlugin = null;
        string? directory = null;
        string? source = null;

        foreach (var (dir, discoverySource) in EnumerateCandidateDirectories())
        {
            if (string.IsNullOrWhiteSpace(dir) || !Directory.Exists(dir))
            {
                continue;
            }

            if (wordPlugin == null)
            {
                var candidate = ProbePluginAssembly(dir, WordExecutableName);
                if (candidate != null)
                {
                    wordPlugin = candidate;
                    directory ??= Path.GetFullPath(dir);
                    source ??= discoverySource;
                }
            }

            if (pptPlugin == null)
            {
                var candidate = ProbePluginAssembly(dir, PptExecutableName);
                if (candidate != null)
                {
                    pptPlugin = candidate;
                    directory ??= Path.GetFullPath(dir);
                    source ??= discoverySource;
                }
            }

            if (wordPlugin != null && pptPlugin != null)
            {
                break;
            }
        }

        if (wordPlugin == null && pptPlugin == null)
        {
            return null;
        }

        return new OfficeWorkerPaths(wordPlugin, pptPlugin, directory ?? AppContext.BaseDirectory, source ?? "Unknown");
    }

    /// <summary>
    /// Picks the plugin assembly path that converts the given source kind.
    /// </summary>
    public static string? ResolveExecutable(OfficeWorkerPaths? paths, SourceKind sourceKind) => sourceKind switch
    {
        SourceKind.WordUpload => paths?.WordExePath,
        SourceKind.PowerPointUpload => paths?.PptExePath,
        _ => null
    };

    private static string? ProbePluginAssembly(string dir, string dllName)
    {
        var full = Path.Combine(dir, dllName);
        return File.Exists(full) ? full : null;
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
