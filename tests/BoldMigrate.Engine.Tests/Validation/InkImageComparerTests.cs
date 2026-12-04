using BoldMigrate.Engine.Validation;
using SkiaSharp;
using Xunit;

namespace BoldMigrate.Engine.Tests.Validation;

/// <summary>
/// These tests pin the behaviour the old browser-side RGB pixel diff got wrong. That diff compared two
/// renders pixel for pixel with no alignment at all, so a few pixels of vertical offset between two
/// different rendering engines scored as a catastrophic failure while a genuinely wrong number blended
/// in. The ink comparer has to score a small vertical shift as near-identical and still score missing
/// content as missing.
/// </summary>
public class InkImageComparerTests : IDisposable
{
    private readonly string _dir = Path.Combine(
        Path.GetTempPath(), "boldmigrate-ink-tests", Guid.NewGuid().ToString("N"));

    public InkImageComparerTests() => Directory.CreateDirectory(_dir);

    public void Dispose()
    {
        try { Directory.Delete(_dir, recursive: true); } catch { /* best effort */ }
        GC.SuppressFinalize(this);
    }

    private const int Width = 300;
    private const int Height = 280;

    /// <summary>The top of each band of "content". The 30-row blank gaps make them separate strips.</summary>
    private static readonly int[] BandTops = { 30, 80, 130, 180 };

    /// <summary>
    /// A synthetic report page: bands of black blocks separated by blank rows, which is what the strip
    /// alignment works on.
    /// </summary>
    private string WritePage(string name, int shiftDown = 0, params int[] omitBands)
    {
        var path = Path.Combine(_dir, name);
        using var bitmap = new SKBitmap(new SKImageInfo(Width, Height, SKColorType.Rgba8888, SKAlphaType.Opaque));
        using (var canvas = new SKCanvas(bitmap))
        {
            canvas.Clear(SKColors.White);
            using var paint = new SKPaint { Color = SKColors.Black, IsAntialias = false };
            for (var band = 0; band < BandTops.Length; band++)
            {
                if (omitBands.Contains(band)) continue;
                var top = BandTops[band] + shiftDown;

                // A few blocks of differing widths, so each band has its own horizontal ink profile.
                canvas.DrawRect(SKRect.Create(20, top, 90, 16), paint);
                canvas.DrawRect(SKRect.Create(140, top, 40 + band * 10, 16), paint);
                canvas.DrawRect(SKRect.Create(220, top + 4, 55, 8), paint);
            }
        }

        using var image = SKImage.FromBitmap(bitmap);
        using var data = image.Encode(SKEncodedImageFormat.Png, 100);
        using var stream = File.Create(path);
        data.SaveTo(stream);
        return path;
    }

    private string WriteBlankPage(string name)
    {
        var path = Path.Combine(_dir, name);
        using var bitmap = new SKBitmap(new SKImageInfo(Width, Height, SKColorType.Rgba8888, SKAlphaType.Opaque));
        using (var canvas = new SKCanvas(bitmap))
        {
            canvas.Clear(SKColors.White);
        }

        using var image = SKImage.FromBitmap(bitmap);
        using var data = image.Encode(SKEncodedImageFormat.Png, 100);
        using var stream = File.Create(path);
        data.SaveTo(stream);
        return path;
    }

    private static int CountPixels(string png, Func<SKColor, bool> predicate)
    {
        using var bitmap = SKBitmap.Decode(png);
        Assert.NotNull(bitmap);
        var count = 0;
        for (var y = 0; y < bitmap.Height; y++)
        {
            for (var x = 0; x < bitmap.Width; x++)
            {
                if (predicate(bitmap.GetPixel(x, y))) count++;
            }
        }
        return count;
    }

    private static bool IsRed(SKColor c) => c.Red > 180 && c.Green < 80 && c.Blue < 80;

    private static bool IsBlue(SKColor c) => c.Blue > 180 && c.Red < 80;

    [Fact]
    public void Compare_IdenticalImages_ScoresOne()
    {
        var a = WritePage("a.png");
        var b = WritePage("b.png");

        var result = InkImageComparer.Compare(a, b, Path.Combine(_dir, "diff.png"));

        Assert.Equal(1.0, result.Score, 6);
        Assert.Equal(1.0, result.FirstFound, 6);
        Assert.Equal(1.0, result.SecondFound, 6);
        Assert.Equal(0, result.Drift);
        Assert.Equal(0, CountPixels(Path.Combine(_dir, "diff.png"), IsRed));
        Assert.Equal(0, CountPixels(Path.Combine(_dir, "diff.png"), IsBlue));
    }

    /// <summary>
    /// The customer's actual complaint: the two engines round row heights differently, so one page's
    /// content sits a few pixels lower. With alignment on, that must read as a near-perfect match, and
    /// the drift must be reported so an operator can see the pages were nudged into line.
    /// </summary>
    [Fact]
    public void Compare_ShiftedDownFourPixels_AlignsToNearPerfectScoreAndReportsDrift()
    {
        var a = WritePage("a.png");
        var shifted = WritePage("shifted.png", shiftDown: 4);

        var result = InkImageComparer.Compare(a, shifted, null, radius: 2, alignStrips: true);

        Assert.True(result.Score > 0.95, $"Expected a near-perfect score after alignment, got {result.Score}.");
        Assert.True(result.Drift >= 4, $"Expected the 4px shift to be reported as drift, got {result.Drift}.");
    }

    /// <summary>Without alignment the same shift is what the old naive diff saw: a much worse score.</summary>
    [Fact]
    public void Compare_ShiftedDownFourPixels_WithoutAlignment_ScoresWorse()
    {
        var a = WritePage("a.png");
        var shifted = WritePage("shifted.png", shiftDown: 4);

        var aligned = InkImageComparer.Compare(a, shifted, null, radius: 2, alignStrips: true);
        var unaligned = InkImageComparer.Compare(a, shifted, null, radius: 2, alignStrips: false);

        Assert.True(aligned.Score > unaligned.Score,
            $"Alignment should improve the score: aligned {aligned.Score}, unaligned {unaligned.Score}.");
    }

    [Fact]
    public void Compare_BlockErasedFromSecondImage_DropsFirstRecallAndPaintsRed()
    {
        var full = WritePage("full.png");
        var missing = WritePage("missing.png", 0, 2);
        var diff = Path.Combine(_dir, "diff.png");

        var result = InkImageComparer.Compare(full, missing, diff, radius: 2, alignStrips: false);

        // The first image has ink the second does not, so the first image's recall is what drops.
        Assert.True(result.FirstFound < 0.9,
            $"Expected the first image's recall to drop when a block is missing, got {result.FirstFound}.");
        Assert.Equal(1.0, result.SecondFound, 6);
        Assert.True(result.Score < 0.95, $"Expected a visibly lower score, got {result.Score}.");

        Assert.True(File.Exists(diff));
        Assert.True(CountPixels(diff, IsRed) > 0, "The diff must paint the missing block red.");
    }

    [Fact]
    public void Compare_BlockErasedFromFirstImage_DropsSecondRecallAndPaintsBlue()
    {
        var missing = WritePage("missing.png", 0, 2);
        var full = WritePage("full.png");
        var diff = Path.Combine(_dir, "diff.png");

        var result = InkImageComparer.Compare(missing, full, diff, radius: 2, alignStrips: false);

        Assert.Equal(1.0, result.FirstFound, 6);
        Assert.True(result.SecondFound < 0.9,
            $"Expected the second image's recall to drop, got {result.SecondFound}.");
        Assert.True(CountPixels(diff, IsBlue) > 0, "The diff must paint the extra block blue.");
    }

    [Fact]
    public void Compare_BothBlank_ScoresOne()
    {
        var a = WriteBlankPage("a.png");
        var b = WriteBlankPage("b.png");

        var result = InkImageComparer.Compare(a, b, null);

        Assert.Equal(1.0, result.Score, 6);
    }

    [Fact]
    public void Compare_BlankAgainstInked_ScoresZero()
    {
        var blank = WriteBlankPage("blank.png");
        var inked = WritePage("inked.png");

        var blankFirst = InkImageComparer.Compare(blank, inked, null);
        var inkedFirst = InkImageComparer.Compare(inked, blank, null);

        Assert.Equal(0.0, blankFirst.Score, 6);
        Assert.Equal(0.0, inkedFirst.Score, 6);
    }

    [Fact]
    public void Compare_DifferentImageSizes_DoesNotThrow()
    {
        var a = WritePage("a.png");

        var tallPath = Path.Combine(_dir, "tall.png");
        using (var bitmap = new SKBitmap(new SKImageInfo(Width + 40, Height + 60, SKColorType.Rgba8888, SKAlphaType.Opaque)))
        {
            using (var canvas = new SKCanvas(bitmap))
            {
                canvas.Clear(SKColors.White);
                using var paint = new SKPaint { Color = SKColors.Black, IsAntialias = false };
                foreach (var top in BandTops)
                {
                    canvas.DrawRect(SKRect.Create(20, top, 90, 16), paint);
                    canvas.DrawRect(SKRect.Create(140, top, 40, 16), paint);
                    canvas.DrawRect(SKRect.Create(220, top + 4, 55, 8), paint);
                }
            }

            using var image = SKImage.FromBitmap(bitmap);
            using var data = image.Encode(SKEncodedImageFormat.Png, 100);
            using var stream = File.Create(tallPath);
            data.SaveTo(stream);
        }

        var result = InkImageComparer.Compare(a, tallPath, Path.Combine(_dir, "diff.png"), radius: 2, alignStrips: true);

        Assert.InRange(result.Score, 0.0, 1.0);
        Assert.True(File.Exists(Path.Combine(_dir, "diff.png")));
    }

    // --- VisualSimilarityScorer -------------------------------------------------------------

    [Theory]
    [InlineData(0, 1)]
    [InlineData(1, 1)]
    [InlineData(2, 2)]
    [InlineData(10, 10)]
    [InlineData(25, 10)]
    [InlineData(-3, 1)]
    public void RadiusForTolerance_ClampsToUsableRange(int tolerance, int expected)
    {
        Assert.Equal(expected, VisualSimilarityScorer.RadiusForTolerance(tolerance));
    }

    [Fact]
    public void Score_IdenticalSnapshots_IsOneHundredAndWritesDiff()
    {
        var source = WritePage("source.png");
        var destination = WritePage("destination.png");
        var diff = Path.Combine(_dir, "report-diff.png");

        var score = VisualSimilarityScorer.Score(source, destination, diff, pixelTolerance: 2);

        Assert.NotNull(score);
        Assert.Equal(100m, score!.Value.Similarity);
        Assert.Equal(diff, score.Value.DiffPath);
        Assert.True(File.Exists(diff));
    }

    [Fact]
    public void Score_ShiftedSnapshot_StaysAboveTheDefaultThreshold()
    {
        var source = WritePage("source.png");
        var destination = WritePage("destination.png", shiftDown: 4);

        var score = VisualSimilarityScorer.Score(source, destination, null, pixelTolerance: 2);

        Assert.NotNull(score);
        // The shipped default for Validation.VisualSimilarityThreshold.
        Assert.True(score!.Value.Similarity >= 95.0m,
            $"A 4px engine shift must not fail the default threshold; scored {score.Value.Similarity}.");
        Assert.True(score.Value.Drift >= 4);
    }

    [Fact]
    public void Score_MissingSnapshot_ReturnsNullRatherThanThrowing()
    {
        var source = WritePage("source.png");

        Assert.Null(VisualSimilarityScorer.Score(source, Path.Combine(_dir, "absent.png"), null, 2));
        Assert.Null(VisualSimilarityScorer.Score(Path.Combine(_dir, "absent.png"), source, null, 2));
    }

    [Fact]
    public void Score_UnreadableSnapshot_ReturnsNullRatherThanThrowing()
    {
        var source = WritePage("source.png");
        var garbage = Path.Combine(_dir, "garbage.png");
        File.WriteAllText(garbage, "this is not a PNG");

        Assert.Null(VisualSimilarityScorer.Score(source, garbage, null, 2));
    }
}
