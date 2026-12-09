using BoldMigrate.Core.Enums;
using BoldMigrate.Core.Interfaces;
using BoldMigrate.Core.Models;
using BoldMigrate.Engine.Logging;
using BoldMigrate.Engine.Upload;
using BoldMigrate.Infrastructure.Data;
using BoldMigrate.Infrastructure.Staging;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace BoldMigrate.Engine.Tests.Upload;

public class UploadGatingTests : IDisposable
{
    private readonly SqliteConnection _connection;
    private readonly MigrationDbContext _dbContext;
    private readonly MigrationStoreRepository _store;
    private readonly string _stagingDir;
    private readonly FileSystemStagingStore _staging;
    private readonly MigrationLogger _logger;

    public UploadGatingTests()
    {
        _connection = new SqliteConnection("DataSource=:memory:");
        _connection.Open();

        var options = new DbContextOptionsBuilder<MigrationDbContext>()
            .UseSqlite(_connection)
            .Options;

        _dbContext = new MigrationDbContext(options);
        _dbContext.Database.EnsureCreated();

        _store = new MigrationStoreRepository(_dbContext);
        _stagingDir = Path.Combine(Path.GetTempPath(), "BoldMigrate_UploadGating_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_stagingDir);
        _staging = new FileSystemStagingStore(_stagingDir);
        _logger = new MigrationLogger(NullLogger<MigrationLogger>.Instance, _store);
    }

    public void Dispose()
    {
        _dbContext.Dispose();
        _connection.Dispose();
        try
        {
            if (Directory.Exists(_stagingDir))
            {
                Directory.Delete(_stagingDir, true);
            }
        }
        catch { }
    }

    [Theory]
    [InlineData(ReportState.AutoPassed, true)]
    [InlineData(ReportState.Approved, true)]
    [InlineData(ReportState.Queued, true)]
    [InlineData(ReportState.Uploaded, true)]
    [InlineData(ReportState.Discovered, false)]
    [InlineData(ReportState.Staged, false)]
    [InlineData(ReportState.Analysed, true)]
    [InlineData(ReportState.Validating, false)]
    [InlineData(ReportState.AwaitingReview, true)]
    [InlineData(ReportState.Flagged, true)]
    [InlineData(ReportState.ValidationFailed, true)]
    [InlineData(ReportState.Blocked, false)]
    [InlineData(ReportState.Excluded, false)]
    [InlineData(ReportState.Uploading, false)]
    [InlineData(ReportState.UploadFailed, false)]
    [InlineData(ReportState.Converting, false)]
    public void IsEligibleForUpload_AcceptsEveryAnalysedReportRegardlessOfValidationOutcome(ReportState state, bool expected)
    {
        var result = UploadLayer.IsEligibleForUpload(state);
        Assert.Equal(expected, result);
    }

    [Fact]
    public async Task UploadEstateAsync_SkipsReportsNotYetAnalysedWithGateSkipLog()
    {
        var runId = Guid.NewGuid();
        var run = new MigrationRun
        {
            Id = runId,
            Status = RunStatus.Uploading,
            SourceServerUrl = "http://ssrs.local/reportserver",
            DestinationServerUrl = "http://boldreports.local"
        };
        await _store.CreateRunAsync(run);

        // Add 2 reports that are not ready to upload: one never analysed, one mid-validation
        var item1 = new CatalogItem
        {
            Id = Guid.NewGuid(),
            RunId = runId,
            ItemType = ItemType.Report,
            Name = "UnanalysedReport",
            SourcePath = "/Sales/UnanalysedReport"
        };
        var record1 = new ReportRecord
        {
            CatalogItemId = item1.Id,
            State = ReportState.Discovered
        };

        var item2 = new CatalogItem
        {
            Id = Guid.NewGuid(),
            RunId = runId,
            ItemType = ItemType.Report,
            Name = "ValidatingReport",
            SourcePath = "/Finance/ValidatingReport"
        };
        var record2 = new ReportRecord
        {
            CatalogItemId = item2.Id,
            State = ReportState.Validating
        };

        await _store.AddCatalogItemsAsync(new[] { item1, item2 });
        await _store.AddReportRecordAsync(record1);
        await _store.AddReportRecordAsync(record2);

        var uploadLayer = new UploadLayer(_store, _staging, _logger);
        var destClient = new DestinationClient("http://boldreports.local/site/site1", "fake-token");

        var uploadResult = await uploadLayer.UploadEstateAsync(runId, destClient, () => false, CancellationToken.None);

        // Both reports should be skipped: neither is ready to upload
        Assert.Equal(0, uploadResult.UploadedCount);
        Assert.False(uploadResult.Paused);

        // Verify report states remain unchanged
        var rec1After = await _store.GetReportRecordAsync(item1.Id);
        var rec2After = await _store.GetReportRecordAsync(item2.Id);
        Assert.NotNull(rec1After);
        Assert.NotNull(rec2After);
        Assert.Equal(ReportState.Discovered, rec1After.State);
        Assert.Equal(ReportState.Validating, rec2After.State);

        // Verify UPLD-GATE-SKIP events were recorded in live logs
        var liveLogs = _logger.GetLiveLog();
        var skipLogs = liveLogs.Where(l => l.EventCode == "UPLD-GATE-SKIP").ToList();

        Assert.Contains(skipLogs, l => l.Message.Contains("UnanalysedReport"));
        Assert.Contains(skipLogs, l => l.Message.Contains("ValidatingReport"));
    }

    /// <summary>
    /// Regression: a paused upload used to return normally, which made the orchestrator mark the
    /// run Uploaded. A half-migrated estate then passed the cutover gates as if it were complete.
    /// </summary>
    [Fact]
    public async Task UploadEstateAsync_WhenPaused_ReportsPausedInsteadOfCompleting()
    {
        var runId = Guid.NewGuid();
        var run = new MigrationRun
        {
            Id = runId,
            Status = RunStatus.Uploading,
            SourceServerUrl = "http://ssrs.local/reportserver",
            DestinationServerUrl = "http://boldreports.local"
        };
        await _store.CreateRunAsync(run);

        var folder = new CatalogItem
        {
            Id = Guid.NewGuid(),
            RunId = runId,
            ItemType = ItemType.Folder,
            Name = "Sales",
            SourcePath = "/Sales"
        };
        var item = new CatalogItem
        {
            Id = Guid.NewGuid(),
            RunId = runId,
            ItemType = ItemType.Report,
            Name = "ApprovedReport",
            SourcePath = "/Sales/ApprovedReport"
        };
        var record = new ReportRecord
        {
            CatalogItemId = item.Id,
            State = ReportState.Approved
        };

        await _store.AddCatalogItemsAsync(new[] { folder, item });
        await _store.AddReportRecordAsync(record);

        var uploadLayer = new UploadLayer(_store, _staging, _logger);
        var destClient = new DestinationClient("http://boldreports.local/site/site1", "fake-token");

        // Paused from the very first stage, as if the operator hit Pause immediately.
        var result = await uploadLayer.UploadEstateAsync(runId, destClient, () => true, CancellationToken.None);

        Assert.True(result.Paused);
        Assert.Equal(0, result.UploadedCount);

        // The approved report must NOT have been consumed by the gate while paused.
        var after = await _store.GetReportRecordAsync(item.Id);
        Assert.NotNull(after);
        Assert.Equal(ReportState.Approved, after.State);
    }
}
