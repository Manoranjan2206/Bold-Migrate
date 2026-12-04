using BoldMigrate.Core.Common;
using BoldMigrate.Core.Configuration;
using BoldMigrate.Core.Enums;
using BoldMigrate.Core.StateMachine;
using Xunit;

namespace BoldMigrate.Core.Tests;

public class HostResolverAndSettingsTests
{
    [Theory]
    [InlineData("http://localhost:8081/ReportServer", "host.docker.internal", "http://host.docker.internal:8081/ReportServer")]
    [InlineData("HTTP://LOCALHOST:8081/ReportServer", "host.docker.internal", "HTTP://host.docker.internal:8081/ReportServer")]
    [InlineData("https://127.0.0.1/ReportServer", "host.docker.internal", "https://host.docker.internal/ReportServer")]
    [InlineData("http://localhost.corp.internal:8081/ReportServer", "host.docker.internal", "http://localhost.corp.internal:8081/ReportServer")]
    [InlineData("https://reports.corp/Reports/localhost", "host.docker.internal", "https://reports.corp/Reports/localhost")]
    public void Resolve_OnlyReplacesLoopbackAuthorityCaseInsensitively(string url, string replacementHost, string expected)
    {
        var prev = Environment.GetEnvironmentVariable("DOTNET_RUNNING_IN_CONTAINER");
        try
        {
            Environment.SetEnvironmentVariable("DOTNET_RUNNING_IN_CONTAINER", "true");
            var actual = HostResolver.Resolve(url);
            Assert.Equal(expected.Replace("host.docker.internal", replacementHost), actual);
        }
        finally
        {
            Environment.SetEnvironmentVariable("DOTNET_RUNNING_IN_CONTAINER", prev);
        }
    }

    [Fact]
    public void ValidateAndNormalize_RejectsReservedShimPathsAndClampsBounds()
    {
        var reserved = new MigrationSettings { UrlShimListenPath = "/api/v2" };
        var (ok1, err1) = reserved.ValidateAndNormalize();
        Assert.False(ok1);
        Assert.NotNull(err1);

        var clamped = new MigrationSettings
        {
            ExtractionMaxParallel = 999,
            UploadMaxParallel = 0,
            ValidationDataAccuracyThreshold = 10m,
            ValidationSampleRowLimit = 99_999_999,
            ValidationRenderDpi = 72,
            UrlShimListenPath = "ReportServer/"
        };
        var (ok2, err2) = clamped.ValidateAndNormalize();
        Assert.True(ok2);
        Assert.Null(err2);
        Assert.Equal(16, clamped.ExtractionMaxParallel);
        Assert.Equal(1, clamped.UploadMaxParallel);
        Assert.Equal(90.0m, clamped.ValidationDataAccuracyThreshold);
        Assert.Equal(1_000_000, clamped.ValidationSampleRowLimit);
        Assert.Equal(96, clamped.ValidationRenderDpi);
        Assert.Equal("/ReportServer", clamped.UrlShimListenPath);
    }

    [Fact]
    public void ReportStateMachine_AllowsReUploadingUploadedReport()
    {
        Assert.True(ReportStateMachine.CanTransition(ReportState.Uploaded, ReportState.Uploading));
    }

    [Theory]
    [InlineData("Server=localhost\\SQLEXPRESS;Database=Sales;", null, false, true)]
    [InlineData("Server=.\\SQLEXPRESS;Database=Sales;", "SQL", false, true)]
    [InlineData("Data Source=(local);Initial Catalog=Sales;", "SQL", false, true)]
    [InlineData("Server=db.corp.local;Database=Sales;", "SQL", false, false)]
    [InlineData("Server=db.corp.local;Database=Sales;", "SQL", true, true)]
    [InlineData("Server=db.corp.local;Database=Sales;TrustServerCertificate=False;", "SQL", true, false)]
    public void SqlConnectionHelper_TrustsLoopbackOrExplicitOptInOnly(
        string connStr,
        string? ext,
        bool allowUntrusted,
        bool expected)
    {
        Assert.Equal(expected, SqlConnectionHelper.ShouldTrustSqlCertificate(connStr, ext, allowUntrusted));
    }

    [Fact]
    public void SqlConnectionHelper_DetectsCertificateChainError()
    {
        Assert.True(SqlConnectionHelper.IsUntrustedCertificateSqlError(-2146893019, "SSL Provider, error: 0 - Generic"));
        Assert.True(SqlConnectionHelper.IsUntrustedCertificateSqlError(0, "The certificate chain was issued by an authority that is not trusted."));
        Assert.False(SqlConnectionHelper.IsUntrustedCertificateSqlError(18456, "Login failed for user 'sa'."));
    }

    [Fact]
    public void SqlConnectionHelper_RemapsHostDatabaseAndTrustCert()
    {
        var updated = SqlConnectionHelper.RemapConnectionString(
            "Data Source=DEV-SQL01;Initial Catalog=Sales_Dev;Integrated Security=True",
            findServer: "DEV-SQL01",
            replaceServer: "PROD-SQL02.corp.local",
            findDatabase: "Sales_Dev",
            replaceDatabase: "Sales_Prod",
            trustServerCertificate: true);

        Assert.Contains("PROD-SQL02.corp.local", updated, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("Sales_Prod", updated, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("TrustServerCertificate=True", updated, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("DEV-SQL01", updated, StringComparison.OrdinalIgnoreCase);
    }

    [Theory]
    [InlineData(null, "Skip")]
    [InlineData("skip", "Skip")]
    [InlineData("OVERWRITE", "Overwrite")]
    [InlineData("Rename", "Rename")]
    [InlineData("invalid", "Skip")]
    public void MigrationSettings_NormalizesConflictPolicy(string? input, string expected)
    {
        var s = new MigrationSettings { UploadConflictPolicy = input ?? string.Empty };
        var (ok, _) = s.ValidateAndNormalize();
        Assert.True(ok);
        Assert.Equal(expected, s.UploadConflictPolicy);
    }

    [Fact]
    public void MigrationSettings_ConversionDefaults_AreSetCorrectly()
    {
        var s = new MigrationSettings();
        Assert.True(s.ConversionKeepEvidence);
        // 0 means "work it out from this machine": the ceiling is memory, not CPU, and a fixed 2
        // held a 64 GB box to a laptop's throughput.
        Assert.Equal(0, s.ConversionMaxParallel);
        Assert.Equal(1600, s.ConversionPerReportBudgetMb);
        Assert.Equal(600, s.ConversionTimeoutSeconds);
        Assert.Equal("auto", s.ConversionDesignerMode);
        Assert.Equal(90, s.ConversionDesignerSeconds);
        Assert.Equal("auto", s.ConversionComparePreview);
        Assert.Equal(2, s.ConversionPreviewPages);
        Assert.Equal(0.96m, s.ConversionDesignImageMatch);
        Assert.Equal(0.75m, s.ConversionPreviewMatch);
        Assert.Equal(4, s.ConversionPreviewRadius);
        Assert.Equal(95, s.ConversionAcceptRate);
        Assert.Equal(98, s.ConversionDesignTarget);
        Assert.Equal(5, s.ConversionExpressionLoops);
        Assert.Equal("Visible", s.ConversionMarkerStyle);
        Assert.True(s.ConversionRepairExpressions);
        Assert.False(s.ConversionAiEnabled);
        Assert.Equal("claude-opus-5-5", s.ConversionAiModel);
        // The repair loop used to default to 0, meaning "run until something stops you" — which in
        // practice was the host killing the worker at 630 s and discarding the best attempt it had.
        Assert.Equal(3, s.ConversionAiAttempts);
        Assert.Equal(900, s.ConversionAiBudgetSeconds);
        Assert.Equal("full", s.ConversionEvidence);
        Assert.Equal(3, s.ConversionAiStall);
        Assert.True(s.ConversionAiImages);
        Assert.Null(s.ConversionDataFolders);
    }

    [Fact]
    public void ValidateAndNormalize_ClampsAndNormalizesConversionSettings()
    {
        var s = new MigrationSettings
        {
            ConversionMaxParallel = 99,
            ConversionTimeoutSeconds = 5,
            ConversionDesignerSeconds = 9999,
            ConversionPreviewPages = 0,
            ConversionDesignImageMatch = 0.10m,
            ConversionPreviewMatch = 5.0m,
            ConversionPreviewRadius = -3,
            ConversionAcceptRate = 10,
            ConversionDesignTarget = 120,
            ConversionExpressionLoops = 42,
            ConversionAiModel = "   ",
            ConversionAiAttempts = 100,
            ConversionAiStall = 0,
            ConversionDataFolders = "  C:\\data\\csv  "
        };

        var (ok, err) = s.ValidateAndNormalize();
        Assert.True(ok);
        Assert.Null(err);
        Assert.Equal(16, s.ConversionMaxParallel);
        Assert.Equal(60, s.ConversionTimeoutSeconds);
        Assert.Equal(600, s.ConversionDesignerSeconds);
        Assert.Equal(1, s.ConversionPreviewPages);
        Assert.Equal(0.50m, s.ConversionDesignImageMatch);
        Assert.Equal(1.00m, s.ConversionPreviewMatch);
        Assert.Equal(0, s.ConversionPreviewRadius);
        Assert.Equal(50, s.ConversionAcceptRate);
        Assert.Equal(100, s.ConversionDesignTarget);
        Assert.Equal(10, s.ConversionExpressionLoops);
        Assert.Equal("claude-opus-5-5", s.ConversionAiModel);
        Assert.Equal(10, s.ConversionAiAttempts);
        Assert.Equal(1, s.ConversionAiStall);
        Assert.Equal("C:\\data\\csv", s.ConversionDataFolders);
    }

    [Theory]
    [InlineData(null, "auto")]
    [InlineData("auto", "auto")]
    [InlineData("HOST", "host")]
    [InlineData("Desktop", "desktop")]
    [InlineData("none", "none")]
    [InlineData("online", "auto")]
    [InlineData("ONLINE", "auto")]
    [InlineData("unexpected", "auto")]
    public void ValidateAndNormalize_NormalizesDesignerMode_AndRejectsOnline(string? input, string expected)
    {
        var s = new MigrationSettings { ConversionDesignerMode = input ?? string.Empty };
        var (ok, _) = s.ValidateAndNormalize();
        Assert.True(ok);
        Assert.Equal(expected, s.ConversionDesignerMode);
        Assert.NotEqual("online", s.ConversionDesignerMode);
    }

    [Theory]
    [InlineData("auto", "auto", "Visible", "Visible")]
    [InlineData("TRUE", "true", "annotation", "Annotation")]
    [InlineData("always", "true", "NONE", "None")]
    [InlineData("false", "false", "bogus", "Visible")]
    [InlineData("never", "false", null, "Visible")]
    public void ValidateAndNormalize_NormalizesComparePreviewAndMarkerStyle(
        string? compareInput, string expectedCompare, string? markerInput, string expectedMarker)
    {
        var s = new MigrationSettings
        {
            ConversionComparePreview = compareInput ?? string.Empty,
            ConversionMarkerStyle = markerInput ?? string.Empty
        };
        var (ok, _) = s.ValidateAndNormalize();
        Assert.True(ok);
        Assert.Equal(expectedCompare, s.ConversionComparePreview);
        Assert.Equal(expectedMarker, s.ConversionMarkerStyle);
    }
}
