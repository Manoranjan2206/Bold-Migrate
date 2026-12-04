using System.IO.Compression;

namespace BoldMigrate.Core.Common;

/// <summary>
/// Validates that uploaded bytes really are the Word or PowerPoint document their file name claims,
/// before they are handed to an out-of-process converter. Catches renamed, truncated, and
/// mismatched files at intake rather than inside the worker.
/// </summary>
public static class OfficeDocumentValidator
{
    private static readonly byte[] ZipSignature = [0x50, 0x4B, 0x03, 0x04];
    private static readonly byte[] CfbSignature = [0xD0, 0xCF, 0x11, 0xE0, 0xA1, 0xB1, 0x1A, 0xE1];
    private static readonly byte[] RtfSignature = "{\\rtf"u8.ToArray();

    /// <summary>
    /// Returns true when <paramref name="content"/> matches the container format implied by
    /// <paramref name="extension"/> (including the leading dot, case-insensitive).
    /// </summary>
    public static bool LooksLikeOfficeDocument(byte[]? content, string? extension)
    {
        if (content == null || content.Length < 8 || string.IsNullOrWhiteSpace(extension))
        {
            return false;
        }

        return extension.ToLowerInvariant() switch
        {
            ".docx" or ".docm" => IsOpenXmlPackage(content, "word/"),
            ".pptx" or ".pptm" => IsOpenXmlPackage(content, "ppt/"),
            ".doc" or ".ppt" => StartsWith(content, CfbSignature),
            ".rtf" => StartsWith(content, RtfSignature),
            _ => false
        };
    }

    private static bool IsOpenXmlPackage(byte[] content, string requiredEntryPrefix)
    {
        if (!StartsWith(content, ZipSignature))
        {
            return false;
        }

        try
        {
            using var ms = new MemoryStream(content, writable: false);
            using var archive = new ZipArchive(ms, ZipArchiveMode.Read);

            var hasContentTypes = false;
            var hasPart = false;

            foreach (var entry in archive.Entries)
            {
                if (string.Equals(entry.FullName, "[Content_Types].xml", StringComparison.OrdinalIgnoreCase))
                {
                    hasContentTypes = true;
                }
                else if (entry.FullName.StartsWith(requiredEntryPrefix, StringComparison.OrdinalIgnoreCase))
                {
                    hasPart = true;
                }

                if (hasContentTypes && hasPart)
                {
                    return true;
                }
            }

            return false;
        }
        catch (InvalidDataException)
        {
            return false;
        }
    }

    private static bool StartsWith(byte[] content, byte[] signature)
    {
        if (content.Length < signature.Length)
        {
            return false;
        }

        for (var i = 0; i < signature.Length; i++)
        {
            if (content[i] != signature[i])
            {
                return false;
            }
        }

        return true;
    }
}
