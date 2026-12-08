namespace BoldMigrate.Api.Hosting;

/// <summary>
/// Per-user locations for the desktop shell's data, staging, logs and per-process scratch.
///
/// Nothing is ever written next to the executable: an installed build lives under
/// <c>C:\Program Files\Bold Reports\Bold Reports Migrate</c>, which a non-administrator cannot
/// write to. The web host and the container keep their own locations and never construct this.
/// Modelled on <c>ReportDesigner.Server.Hosting.AppPaths</c> (ADR-009).
/// </summary>
public sealed class MigrateAppPaths
{
    public const string AppFolderName = "BoldReportsMigrate";
    public const string InstancePrefix = "app_";

    private MigrateAppPaths(string dataRoot, string stagingRoot, string logsRoot, string instanceRoot)
    {
        DataRoot = dataRoot;
        StagingRoot = stagingRoot;
        LogsRoot = logsRoot;
        InstanceRoot = instanceRoot;
    }

    /// <summary>Holds boldmigrate.db, settings.json and the credential vault.</summary>
    public string DataRoot { get; }

    /// <summary>Run-scoped staged definitions, screenshots and evidence.</summary>
    public string StagingRoot { get; }

    /// <summary>Receives boldmigrate-yyyyMMdd.log.</summary>
    public string LogsRoot { get; }

    /// <summary>Per-process scratch (WebView2 profile). Removed on exit.</summary>
    public string InstanceRoot { get; }

    /// <summary>Profile folder handed to the embedded browser.</summary>
    public string BrowserDataFolder => Path.Combine(InstanceRoot, "browser");

    public static MigrateAppPaths ForCurrentProcess() =>
        Create(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), Environment.ProcessId);

    /// <summary>
    /// Builds the layout under an arbitrary root. Tests use it to keep off the real
    /// <c>%LOCALAPPDATA%</c>; the app itself goes through <see cref="ForCurrentProcess"/>.
    /// </summary>
    public static MigrateAppPaths Create(string localAppData, int processId)
    {
        var dataRoot = Path.Combine(localAppData, AppFolderName);
        var instanceName = InstancePrefix + processId.ToString(System.Globalization.CultureInfo.InvariantCulture);

        return new MigrateAppPaths(
            dataRoot,
            Path.Combine(dataRoot, "staging"),
            Path.Combine(dataRoot, "logs"),
            Path.Combine(dataRoot, instanceName));
    }

    public void EnsureCreated()
    {
        Directory.CreateDirectory(DataRoot);
        Directory.CreateDirectory(StagingRoot);
        Directory.CreateDirectory(LogsRoot);
        Directory.CreateDirectory(InstanceRoot);
    }

    /// <summary>Deletes this process's scratch folder. Logs live outside it and are kept.</summary>
    public void CleanupInstance()
    {
        if (!Directory.Exists(InstanceRoot)) return;
        TryDelete(InstanceRoot);
    }

    /// <summary>
    /// Removes scratch folders left by runs that ended without cleaning up (crash, forced exit)
    /// and whose process is no longer alive.
    /// </summary>
    public void RemoveStaleInstances(Func<int, bool> isProcessRunning)
    {
        if (!Directory.Exists(DataRoot)) return;

        foreach (var dir in Directory.GetDirectories(DataRoot, InstancePrefix + "*"))
        {
            var suffix = Path.GetFileName(dir)[InstancePrefix.Length..];
            if (int.TryParse(suffix, System.Globalization.NumberStyles.None,
                    System.Globalization.CultureInfo.InvariantCulture, out var pid) &&
                !IsSameOrInside(dir, InstanceRoot) &&
                !isProcessRunning(pid))
            {
                TryDelete(dir);
            }
        }
    }

    public static bool IsProcessRunning(int processId)
    {
        try
        {
            using var process = System.Diagnostics.Process.GetProcessById(processId);
            return !process.HasExited;
        }
        catch (ArgumentException)
        {
            return false;
        }
        catch (InvalidOperationException)
        {
            return false;
        }
    }

    private static void TryDelete(string dir)
    {
        try
        {
            Directory.Delete(dir, recursive: true);
        }
        catch (IOException)
        {
            // A WebView2 process may still hold the profile; the next start collects it.
        }
        catch (UnauthorizedAccessException)
        {
        }
    }

    private static bool IsSameOrInside(string path, string folder)
    {
        var full = Path.GetFullPath(path).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        var root = Path.GetFullPath(folder).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        var comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        return string.Equals(full, root, comparison) || full.StartsWith(root + Path.DirectorySeparatorChar, comparison);
    }
}
