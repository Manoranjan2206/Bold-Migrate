using System.Diagnostics.CodeAnalysis;

namespace BoldReports.Convertor.CrystalReportToSSRS.Web;

/// <summary>Checks an uploaded file name and resolves it to a path inside a job's input folder.</summary>
public static class UploadPath
{
    private static readonly char[] Separators = ['/', '\\'];

    private static readonly HashSet<string> ReservedNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "CON", "PRN", "AUX", "NUL",
        "COM1", "COM2", "COM3", "COM4", "COM5", "COM6", "COM7", "COM8", "COM9",
        "LPT1", "LPT2", "LPT3", "LPT4", "LPT5", "LPT6", "LPT7", "LPT8", "LPT9",
    };

    /// <summary>
    /// Resolves <paramref name="uploadedName"/> (a file name or a relative path such as <c>Sales/Monthly.rpt</c>) under
    /// <paramref name="inputFolder"/>, or gives the reason it is rejected.
    /// </summary>
    /// <param name="uploadedName">The name the browser sent.</param>
    /// <param name="inputFolder">The job's input folder.</param>
    /// <param name="fullPath">The resolved full path when the name is accepted.</param>
    /// <param name="reason">Why the name is rejected.</param>
    /// <returns><see langword="true"/> when the name is accepted.</returns>
    public static bool TryResolve(string? uploadedName, string inputFolder, [NotNullWhen(true)] out string? fullPath, [NotNullWhen(false)] out string? reason)
    {
        ArgumentException.ThrowIfNullOrEmpty(inputFolder);
        fullPath = null;
        if (string.IsNullOrWhiteSpace(uploadedName))
        {
            reason = "A file has no name.";
            return false;
        }

        if (Path.IsPathRooted(uploadedName) || uploadedName.Contains(':', StringComparison.Ordinal))
        {
            reason = $"'{uploadedName}' is not a relative file name.";
            return false;
        }

        if (!uploadedName.EndsWith(".rpt", StringComparison.OrdinalIgnoreCase))
        {
            reason = $"'{uploadedName}' is not a Crystal report (.rpt).";
            return false;
        }

        var segments = uploadedName.Split(Separators);
        var invalid = Path.GetInvalidFileNameChars();
        foreach (var segment in segments)
        {
            if (segment.Length == 0 || segment == "." || segment == ".." || segment.IndexOfAny(invalid) >= 0
                || segment.EndsWith('.') || segment.EndsWith(' ') || ReservedNames.Contains(Path.GetFileNameWithoutExtension(segment)))
            {
                reason = $"'{uploadedName}' holds a folder or file name that is not allowed.";
                return false;
            }
        }

        var root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(inputFolder)) + Path.DirectorySeparatorChar;
        var candidate = Path.GetFullPath(Path.Combine([root, .. segments]));
        if (!candidate.StartsWith(root, StringComparison.OrdinalIgnoreCase))
        {
            reason = $"'{uploadedName}' points outside the upload folder.";
            return false;
        }

        fullPath = candidate;
        reason = null;
        return true;
    }
}
