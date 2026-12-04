using SkiaSharp;

namespace BoldMigrate.Engine.Ai;

/// <summary>
/// Gets report renders down to a size the models actually use.
///
/// A full-page Bold Reports screenshot is routinely 2000px+ on the long edge and several megabytes.
/// Past roughly 1568px nothing in the image is resolved any further — the pixels are paid for and
/// then discarded — and every provider caps the request body, so an oversized attachment fails the
/// call rather than improving the verdict.
/// </summary>
public static class AiImagePreparer
{
    /// <summary>Per-attachment ceiling, measured on the base64 text rather than the bytes.</summary>
    public const int MaxBase64Bytes = 3_500_000;

    public const int DefaultMaxEdge = 1568;

    public sealed record Prepared(byte[] Data, string MediaType, int Width, int Height, bool Resized);

    /// <summary>
    /// Downscales <paramref name="png"/> so its longest edge is at most <paramref name="maxEdge"/>,
    /// re-encoding as PNG. Returns the original bytes unchanged when it is already small enough or
    /// when the image cannot be decoded — an unreadable attachment is the caller's problem to
    /// report, not something to swallow here.
    /// </summary>
    public static Prepared Prepare(byte[] png, int maxEdge = DefaultMaxEdge)
    {
        ArgumentNullException.ThrowIfNull(png);

        var edge = maxEdge <= 0 ? DefaultMaxEdge : Math.Clamp(maxEdge, 256, 4096);

        using var bitmap = SKBitmap.Decode(png);
        if (bitmap == null) return new Prepared(png, "image/png", 0, 0, false);

        var longest = Math.Max(bitmap.Width, bitmap.Height);
        if (longest <= edge)
        {
            return new Prepared(png, "image/png", bitmap.Width, bitmap.Height, false);
        }

        var scale = (double)edge / longest;
        var width = Math.Max(1, (int)Math.Round(bitmap.Width * scale));
        var height = Math.Max(1, (int)Math.Round(bitmap.Height * scale));

        using var scaled = bitmap.Resize(new SKImageInfo(width, height), new SKSamplingOptions(SKFilterMode.Linear, SKMipmapMode.Linear));
        if (scaled == null) return new Prepared(png, "image/png", bitmap.Width, bitmap.Height, false);

        using var image = SKImage.FromBitmap(scaled);
        using var encoded = image.Encode(SKEncodedImageFormat.Png, 90);
        if (encoded == null) return new Prepared(png, "image/png", bitmap.Width, bitmap.Height, false);

        return new Prepared(encoded.ToArray(), "image/png", width, height, true);
    }

    /// <summary>
    /// True when the attachment is small enough to send. Base64 inflates by 4/3, and that is what
    /// counts against a provider's request limit.
    /// </summary>
    public static bool FitsBudget(byte[] data) =>
        data != null && Base64Length(data.Length) <= MaxBase64Bytes;

    public static long Base64Length(int byteCount) => ((long)byteCount + 2) / 3 * 4;
}
