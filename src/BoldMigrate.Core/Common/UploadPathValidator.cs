namespace BoldMigrate.Core.Common;

/// <summary>
/// Safely resolves user-supplied upload file names or relative paths within a trusted root directory.
/// </summary>
public static class UploadPathValidator
{
    private static readonly HashSet<string> DosDeviceNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "CON", "PRN", "AUX", "NUL",
        "COM1", "COM2", "COM3", "COM4", "COM5", "COM6", "COM7", "COM8", "COM9",
        "LPT1", "LPT2", "LPT3", "LPT4", "LPT5", "LPT6", "LPT7", "LPT8", "LPT9"
    };

    private static readonly char[] ExtraInvalidChars = ['<', '>', ':', '"', '|', '?', '*'];

    public static bool TryResolve(
        string rawFileName,
        string rootFolder,
        string[] allowedExtensions,
        out string targetPath,
        out string? error)
    {
        targetPath = string.Empty;

        if (string.IsNullOrWhiteSpace(rootFolder))
        {
            error = "Upload root folder is required.";
            return false;
        }

        if (string.IsNullOrWhiteSpace(rawFileName))
        {
            error = "File name is required.";
            return false;
        }

        if (rawFileName.IndexOf('\0') >= 0)
        {
            error = "File name contains invalid characters.";
            return false;
        }

        if (rawFileName.Contains(':', StringComparison.Ordinal))
        {
            error = "File name cannot contain ':' characters.";
            return false;
        }

        if (rawFileName.StartsWith('/') || rawFileName.StartsWith('\\') || Path.IsPathRooted(rawFileName))
        {
            error = "Rooted or UNC file paths are not allowed.";
            return false;
        }

        if (rawFileName.EndsWith('/') || rawFileName.EndsWith('\\'))
        {
            error = "File name cannot end with a directory separator.";
            return false;
        }

        var normalized = rawFileName.Replace('\\', '/');
        var rawSegments = normalized.Split('/');
        var invalidOsChars = Path.GetInvalidFileNameChars();

        foreach (var rawSeg in rawSegments)
        {
            if (string.IsNullOrEmpty(rawSeg))
            {
                error = "File path contains empty segments.";
                return false;
            }

            if (rawSeg is "." or ".." || rawSeg.Contains("..", StringComparison.Ordinal))
            {
                error = "File path cannot contain '.' or '..' traversal segments.";
                return false;
            }

            if (rawSeg.EndsWith('.') || rawSeg.EndsWith(' '))
            {
                error = "Path segments cannot end with a dot or space.";
                return false;
            }

            if (rawSeg.IndexOfAny(invalidOsChars) >= 0 ||
                rawSeg.IndexOfAny(ExtraInvalidChars) >= 0 ||
                rawSeg.Any(ch => ch < 0x20))
            {
                error = "File path contains invalid filename characters.";
                return false;
            }

            var stem = rawSeg.Split('.')[0];
            if (DosDeviceNames.Contains(rawSeg) || DosDeviceNames.Contains(stem))
            {
                error = $"Reserved device name '{rawSeg}' is not allowed.";
                return false;
            }
        }

        var leafName = rawSegments[^1];
        if (allowedExtensions is { Length: > 0 })
        {
            var ext = Path.GetExtension(leafName);
            if (string.IsNullOrEmpty(ext) ||
                !allowedExtensions.Any(a => string.Equals(a, ext, StringComparison.OrdinalIgnoreCase)))
            {
                error = $"File extension '{ext}' is not allowed.";
                return false;
            }
        }

        var canonicalRoot = Path.GetFullPath(rootFolder);
        var rootPrefix = canonicalRoot.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) + Path.DirectorySeparatorChar;

        var combinedSegments = new string[rawSegments.Length + 1];
        combinedSegments[0] = canonicalRoot;
        Array.Copy(rawSegments, 0, combinedSegments, 1, rawSegments.Length);

        var resolved = Path.GetFullPath(Path.Combine(combinedSegments));
        var comparison = OperatingSystem.IsLinux()
            ? StringComparison.Ordinal
            : StringComparison.OrdinalIgnoreCase;

        if (!resolved.StartsWith(rootPrefix, comparison) || resolved.Equals(canonicalRoot, comparison))
        {
            error = "Resolved upload path escapes the target root directory.";
            return false;
        }

        targetPath = resolved;
        error = null;
        return true;
    }
}
