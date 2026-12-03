using BoldMigrate.Core.Configuration;
using BoldMigrate.Engine.Conversion;

namespace BoldMigrate.Engine.Tests;

/// <summary>
/// How wide a Crystal conversion runs. The ceiling is memory, not CPU: a full-evidence conversion
/// holds a net48 worker, a headless browser and up to two renderers at once. The old hard
/// <c>Clamp(…, 1, 4)</c> meant a 64 GB machine converted no faster than a laptop and never said why.
/// </summary>
public class CrystalParallelismTests
{
    private static MigrationSettings Settings(int maxParallel = 0, int budgetMb = 1600)
    {
        var s = new MigrationSettings
        {
            ConversionMaxParallel = maxParallel,
            ConversionPerReportBudgetMb = budgetMb
        };
        s.ValidateAndNormalize();
        return s;
    }

    [Fact]
    public void AnExplicitSettingIsTheOperatorsDecisionAndIsUsedAsGiven()
    {
        var decision = CrystalConversionService.ResolveParallelism(Settings(maxParallel: 6), "full");

        Assert.Equal(6, decision.Value);
        Assert.Contains("Conversion.MaxParallel", decision.Reason);
    }

    [Fact]
    public void AnExplicitSettingIsStillHeldUnderTheHardCeiling()
    {
        // ValidateAndNormalize already clamps to 16; this proves the resolver does not undo that.
        var settings = new MigrationSettings { ConversionMaxParallel = 999 };
        settings.ValidateAndNormalize();

        Assert.Equal(16, CrystalConversionService.ResolveParallelism(settings, "full").Value);
    }

    [Fact]
    public void ZeroMeansWorkItOutAndNeverReturnsLessThanOne()
    {
        var decision = CrystalConversionService.ResolveParallelism(Settings(), "full");

        Assert.InRange(decision.Value, 1, 8);
        Assert.False(string.IsNullOrWhiteSpace(decision.Reason));
    }

    [Fact]
    public void AnAbsurdMemoryBudgetCapsItAtOneRatherThanAtZero()
    {
        // 8 GB per report: on any ordinary machine this allows a single conversion. It must still
        // convert — "nought at a time" is not a throughput decision, it is a hang.
        var decision = CrystalConversionService.ResolveParallelism(Settings(budgetMb: 8192), "full");

        Assert.True(decision.Value >= 1);
    }

    [Fact]
    public void ALeanerEvidenceTierIsAllowedToRunWider()
    {
        // A full-evidence conversion holds a headless browser; "none" holds none at all. On a machine
        // whose memory and CPU allow it, the leaner tier must not be held to the full tier's ceiling.
        var full = CrystalConversionService.ResolveParallelism(Settings(budgetMb: 256), "full");
        var none = CrystalConversionService.ResolveParallelism(Settings(budgetMb: 256), "none");

        Assert.True(none.Value >= full.Value);
    }

    [Fact]
    public void TheReasonAlwaysNamesTheLimitThatApplied()
    {
        var decision = CrystalConversionService.ResolveParallelism(Settings(budgetMb: 8192), "full");

        // Whatever the machine, the log line has to tell the operator which ceiling they hit, or the
        // only remedy is guesswork.
        Assert.True(
            decision.Reason.Contains("memory") ||
            decision.Reason.Contains("CPU") ||
            decision.Reason.Contains("evidence tier"),
            $"unhelpful reason: {decision.Reason}");
    }

    [Fact]
    public void TheMemoryBudgetIsClampedToSomethingAReportCanActuallyRunIn()
    {
        var tiny = new MigrationSettings { ConversionPerReportBudgetMb = 1 };
        tiny.ValidateAndNormalize();
        Assert.Equal(256, tiny.ConversionPerReportBudgetMb);

        var huge = new MigrationSettings { ConversionPerReportBudgetMb = 999999 };
        huge.ValidateAndNormalize();
        Assert.Equal(8192, huge.ConversionPerReportBudgetMb);
    }

    [Fact]
    public void TheBisectBudgetIsBoundedAndZeroStillMeansNoLimit()
    {
        var off = new MigrationSettings { ConversionExpressionBisectBudget = 0 };
        off.ValidateAndNormalize();
        Assert.Equal(0, off.ConversionExpressionBisectBudget);

        var low = new MigrationSettings { ConversionExpressionBisectBudget = 1 };
        low.ValidateAndNormalize();
        // A budget of one cannot complete even the two sanity renders a bisection opens with, so the
        // floor is high enough to reach a verdict.
        Assert.Equal(4, low.ConversionExpressionBisectBudget);

        var high = new MigrationSettings { ConversionExpressionBisectBudget = 10_000 };
        high.ValidateAndNormalize();
        Assert.Equal(200, high.ConversionExpressionBisectBudget);

        Assert.Equal(20, new MigrationSettings().ConversionExpressionBisectBudget);
    }
}
