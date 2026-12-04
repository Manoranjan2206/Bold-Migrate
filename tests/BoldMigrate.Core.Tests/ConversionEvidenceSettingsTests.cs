using BoldMigrate.Core.Configuration;

namespace BoldMigrate.Core.Tests;

/// <summary>
/// The host's half of the evidence tiers and the bounded AI repair loop. These values travel to the net48
/// worker as command-line options, so a value the host lets through unclamped is a value the worker has to
/// defend itself against.
/// </summary>
public class ConversionEvidenceSettingsTests
{
    static MigrationSettings Normalized(string? evidence = null, int? attempts = null, int? budget = null)
    {
        var settings = new MigrationSettings();
        if (evidence != null) settings.ConversionEvidence = evidence;
        if (attempts.HasValue) settings.ConversionAiAttempts = attempts.Value;
        if (budget.HasValue) settings.ConversionAiBudgetSeconds = budget.Value;
        settings.ValidateAndNormalize();
        return settings;
    }

    [Fact]
    public void FullEvidenceIsTheDefault()
    {
        Assert.Equal("full", new MigrationSettings().ConversionEvidence);
        Assert.Equal("full", Normalized().ConversionEvidence);
    }

    [Theory]
    [InlineData("full", "full")]
    [InlineData("Essential", "essential")]
    [InlineData("NONE", "none")]
    public void AKnownTierSurvivesNormalization(string written, string expected) =>
        Assert.Equal(expected, Normalized(written).ConversionEvidence);

    [Theory]
    [InlineData("")]
    [InlineData("  ")]
    [InlineData("cheap")]
    public void AnUnreadableTierBecomesTheCompleteOne(string written) =>
        // Erring towards more evidence: a mistyped setting must not quietly remove the proof an operator
        // signs off against.
        Assert.Equal("full", Normalized(written).ConversionEvidence);

    [Fact]
    public void TheAiRepairLoopIsAlwaysBounded()
    {
        // 0 used to mean "run until something stops you"; it now means the default of three.
        Assert.Equal(3, Normalized(attempts: 0).ConversionAiAttempts);
        Assert.Equal(3, Normalized(attempts: -1).ConversionAiAttempts);
        Assert.Equal(10, Normalized(attempts: 500).ConversionAiAttempts);
        Assert.Equal(4, Normalized(attempts: 4).ConversionAiAttempts);
    }

    [Fact]
    public void TheAiBudgetIsClampedToSomethingAWorkerCanSurvive()
    {
        Assert.Equal(900, new MigrationSettings().ConversionAiBudgetSeconds);
        Assert.Equal(60, Normalized(budget: 1).ConversionAiBudgetSeconds);
        Assert.Equal(3600, Normalized(budget: 99999).ConversionAiBudgetSeconds);
        Assert.Equal(600, Normalized(budget: 600).ConversionAiBudgetSeconds);
    }

    [Fact]
    public void NormalizeEvidenceIsPublicSoCallersDoNotInventTheirOwnSpelling()
    {
        // The API controller normalizes the per-request override with the same method the settings use;
        // two spellings of "essential" reaching the worker would be a silently different conversion.
        Assert.Equal("essential", MigrationSettings.NormalizeEvidence(" ESSENTIAL "));
        Assert.Equal("full", MigrationSettings.NormalizeEvidence(null));
    }
}
