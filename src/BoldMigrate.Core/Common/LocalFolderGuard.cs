namespace BoldMigrate.Core.Common;

/// <summary>
/// Validates local source/log directory paths against path-traversal, UNC/device paths,
/// and optional <see cref="Configuration.MigrationSettings.AllowedLocalFolderRoots"/>.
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
            }
        }

        return full;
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
