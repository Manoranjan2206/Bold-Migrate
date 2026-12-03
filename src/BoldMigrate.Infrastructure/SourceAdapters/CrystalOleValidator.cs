using OpenMcdf;

namespace BoldMigrate.Infrastructure.SourceAdapters;

/// <summary>
/// Validates that a candidate .rpt file is a structurally valid OLE Compound File Binary (CFB)
/// document before it is passed to the native Crystal print engine.
/// </summary>
public static class CrystalOleValidator
{
    private static readonly byte[] CfbSignature = [0xD0, 0xCF, 0x11, 0xE0, 0xA1, 0xB1, 0x1A, 0xE1];

    public static bool IsValidOleCompoundFile(string? path)
    {
        if (string.IsNullOrWhiteSpace(path)) return false;

        try
        {
            if (!File.Exists(path)) return false;

            using (var fs = File.OpenRead(path))
            {
                if (!HasValidHeader(fs)) return false;
            }

            using var root = RootStorage.OpenRead(path, StorageModeFlags.None);
            // Force directory/FAT traversal so corrupt directory chains fail before reaching crpe32.
            foreach (var _ in root.EnumerateEntries())
            {
                break;
            }

            return true;
        }
        catch
        {
            return false;
        }
    }

    public static bool IsValidOleCompoundFile(byte[]? data)
    {
        if (data == null || data.Length < 512) return false;
        if (!data.AsSpan(0, CfbSignature.Length).SequenceEqual(CfbSignature)) return false;

        try
        {
            using var ms = new MemoryStream(data, writable: false);
            return ValidateStreamCore(ms);
        }
        catch
        {
            return false;
        }
    }

    public static bool IsValidOleCompoundFile(Stream? stream)
    {
        if (stream == null || !stream.CanRead) return false;

        try
        {
            if (!stream.CanSeek)
            {
                using var copy = new MemoryStream();
                stream.CopyTo(copy);
                if (copy.Length < 512) return false;
                copy.Position = 0;
                return HasValidHeader(copy) && ValidateStreamCore(copy);
            }

            var originalPosition = stream.Position;
            try
            {
                if (stream.Length - originalPosition < 512) return false;
                if (!HasValidHeader(stream)) return false;

                stream.Position = originalPosition;
                return ValidateStreamCore(stream);
            }
            finally
            {
                try { stream.Position = originalPosition; } catch { }
            }
        }
        catch
        {
            return false;
        }
    }

    private static bool HasValidHeader(Stream stream)
    {
        Span<byte> header = stackalloc byte[8];
        var totalRead = 0;
        while (totalRead < header.Length)
        {
            var read = stream.Read(header[totalRead..]);
            if (read == 0) return false;
            totalRead += read;
        }

        return header.SequenceEqual(CfbSignature);
    }

    private static bool ValidateStreamCore(Stream stream)
    {
        var flags = StorageModeFlags.LeaveOpen;
        if (stream.CanSeek && stream.Position != 0)
        {
            // OpenMcdf reads the CFB header starting at offset 0 of the stream.
            using var slice = new MemoryStream();
            stream.CopyTo(slice);
            slice.Position = 0;
            using var rootSlice = RootStorage.Open(slice, flags);
            foreach (var _ in rootSlice.EnumerateEntries())
            {
                break;
            }
            return true;
        }

        using var root = RootStorage.Open(stream, flags);
        foreach (var _ in root.EnumerateEntries())
        {
            break;
        }
        return true;
    }
}
