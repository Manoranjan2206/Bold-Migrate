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
                var candidate = Path.Combine(dir, WordExecutableName);
                if (File.Exists(candidate))
                {
                    wordExe = candidate;
                    directory ??= Path.GetFullPath(dir);
                    source ??= discoverySource;
                }
            }

            if (pptExe == null)
            {
                var candidate = Path.Combine(dir, PptExecutableName);
                if (File.Exists(candidate))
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

        yield return (Path.Combine(AppContext.BaseDirectory, "office-workers"), "AppBase/office-workers");
        yield return (AppContext.BaseDirectory, "AppBase");

        var searchRoots = new[] { AppContext.BaseDirectory, Directory.GetCurrentDirectory() }
            .Where(d => !string.IsNullOrWhiteSpace(d))
            .Distinct(StringComparer.OrdinalIgnoreCase);

        foreach (var start in searchRoots)
        {
            var curr = start;
            for (var depth = 0; depth < 7; depth++)
            {
                foreach (var project in new[] { "BoldMigrate.Workers.Word", "BoldMigrate.Workers.Ppt" })
                {
                    yield return (Path.Combine(curr, "src", project, "bin", "Release"), "Repo:Release");
                    yield return (Path.Combine(curr, "src", project, "bin", "Debug"), "Repo:Debug");
                }

                var parent = Directory.GetParent(curr);
                if (parent == null) break;
                curr = parent.FullName;
            }
        }
    }
}
