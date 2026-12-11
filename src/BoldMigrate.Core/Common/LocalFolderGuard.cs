namespace BoldMigrate.Core.Common;

/// <summary>
/// Validates local source/log directory paths against path-traversal, UNC/device paths, operating
/// system directories, and optional <see cref="Configuration.MigrationSettings.AllowedLocalFolderRoots"/>.
/// </summary>
public static class LocalFolderGuard
{
    public static string ValidateFolderPath(string path, IEnumerable<string>? allowedRoots = null)
    {
        return ValidateFolderPath(path, nameof(path), allowedRoots);
    }

    public static string ValidateFolderPath(string path, string paramName, IEnumerable<string>? allowedRoots = null)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            throw new ArgumentException($"{paramName} is required.", paramName);
        }

        if (path.IndexOf('\0') >= 0)
        {
            throw new ArgumentException($"{paramName} contains invalid null characters.", paramName);
        }

        if (path.Contains("..", StringComparison.Ordinal))
        {
            throw new InvalidOperationException($"{paramName} cannot contain '..' path traversal segments.");
        }

        var trimmed = path.Trim();

        // A UNC path makes Windows authenticate outbound to the named share, leaking NTLM material
        // for the service account, and device paths bypass normal path normalisation entirely.
        if (trimmed.StartsWith(@"\\", StringComparison.Ordinal) ||
            trimmed.StartsWith("//", StringComparison.Ordinal) ||
            trimmed.StartsWith(@"\\?\", StringComparison.Ordinal) ||
            trimmed.StartsWith(@"\\.\", StringComparison.Ordinal))
        {
            throw new UnauthorizedAccessException(
                $"{paramName} must be a local directory. UNC and device paths are not allowed.");
        }

        var full = Path.TrimEndingDirectorySeparator(Path.GetFullPath(trimmed));
        var fullNormalized = full.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);

        if (allowedRoots != null)
        {
            var roots = allowedRoots.Where(r => !string.IsNullOrWhiteSpace(r)).ToArray();
            if (roots.Length > 0)
            {
                var comparison = OperatingSystem.IsLinux()
                    ? StringComparison.Ordinal
                    : StringComparison.OrdinalIgnoreCase;

                var allowed = roots.Any(r =>
                {
                    var rootTrimmed = Path.GetFullPath(r.Trim()).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
                    var rootWithSep = rootTrimmed + Path.DirectorySeparatorChar;
                    return fullNormalized.Equals(rootTrimmed, comparison) ||
                           full.StartsWith(rootWithSep, comparison);
                });

                if (!allowed)
                {
                    throw new UnauthorizedAccessException(
                        $"Path '{full}' for {paramName} is outside BoldReportsMigrate:AllowedLocalFolderRoots.");
                }

                // An explicitly configured root is the operator saying "this one", so it wins over
                // the operating-system deny list below.
                return full;
            }
        }

        if (IsOperatingSystemPath(fullNormalized))
        {
            throw new UnauthorizedAccessException(
                $"Path '{full}' for {paramName} is an operating system directory and cannot be browsed or imported. " +
                "Add it to BoldReportsMigrate:AllowedLocalFolderRoots if that is genuinely where your reports live.");
        }

        return full;
    }

    /// <summary>
    /// Operating system directories that never hold a report estate.
    ///
    /// With no <c>AllowedLocalFolderRoots</c> configured — which is the shipped default — the folder
    /// browser and local-folder import would happily enumerate <c>C:\Windows\System32</c> or
    /// <c>/etc</c>. Nothing is gained by allowing it: an operator picking a source folder is
    /// pointing at their own reports, not at the OS. Restricting the default to "anywhere except
    /// the system" keeps the folder picker usable while closing host reconnaissance.
    /// </summary>
    private static bool IsOperatingSystemPath(string fullNormalized)
    {
        foreach (var denied in DeniedRoots())
        {
            if (string.IsNullOrWhiteSpace(denied)) continue;

            var comparison = OperatingSystem.IsLinux() ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase;
            var normalizedDenied = Path.TrimEndingDirectorySeparator(Path.GetFullPath(denied));

            if (fullNormalized.Equals(normalizedDenied, comparison) ||
                fullNormalized.StartsWith(normalizedDenied + Path.DirectorySeparatorChar, comparison))
            {
                return true;
            }
        }

        return false;
    }

    private static IEnumerable<string> DeniedRoots()
    {
        if (OperatingSystem.IsWindows())
        {
            yield return Environment.GetFolderPath(Environment.SpecialFolder.Windows);
            yield return Environment.GetFolderPath(Environment.SpecialFolder.System);
            yield return Environment.GetFolderPath(Environment.SpecialFolder.SystemX86);
            yield return Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
            yield return Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86);
            yield break;
        }

        yield return "/proc";
        yield return "/sys";
        yield return "/dev";
        yield return "/etc";
        yield return "/boot";
        yield return "/root";
    }

    public static bool TryValidateFolderPath(
        string? path,
        IEnumerable<string>? allowedRoots,
        out string fullPath,
        out string? error)
    {
        fullPath = string.Empty;
        try
        {
            fullPath = ValidateFolderPath(path ?? string.Empty, allowedRoots);
            error = null;
            return true;
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or UnauthorizedAccessException)
        {
            error = ex.Message;
            return false;
        }
    }
}
