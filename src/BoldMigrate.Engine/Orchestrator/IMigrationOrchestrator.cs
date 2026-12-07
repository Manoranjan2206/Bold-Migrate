using BoldMigrate.Core.Dto;
using BoldMigrate.Core.Enums;
using BoldMigrate.Core.Models;
using BoldMigrate.Engine.Conversion;

namespace BoldMigrate.Engine.Orchestrator;

public interface IMigrationOrchestrator
{
    DateTime LastHeartbeatUtc { get; }
    Task<MigrationRun> CreateOrGetActiveRunAsync(string name, string sourceUrl, CancellationToken ct = default);
    Task<MigrationRun> CreateOrGetActiveRunAsync(string name, string sourceUrl, SourceKind sourceKind, CancellationToken ct = default);
    Task<MigrationRun?> GetRunAsync(Guid runId, CancellationToken ct = default);
    Task<MigrationRun?> GetActiveRunAsync(CancellationToken ct = default);
    Task StartFetchAsync(Guid runId, CancellationToken ct = default);
    Task<LocalFolderDiscoverResult> DiscoverLocalFolderAsync(Guid runId, LocalFolderDiscoverRequest request, CancellationToken ct = default);
    Task<LocalFolderDiscoverResult> UploadLocalFolderFilesAsync(Guid runId, IReadOnlyList<(string RelativePath, byte[] Content)> files, string? sourceLabel = null, CancellationToken ct = default);
    Task StartConversionAsync(Guid runId, CrystalConvertOverrides? overrides = null, CancellationToken ct = default);
    Task StartOfficeConversionAsync(Guid runId, IReadOnlyCollection<Guid>? reportIds = null, CancellationToken ct = default);
    Task<int> ReclassifyRunAsync(Guid runId, CancellationToken ct = default);
    Task StartCheckAsync(Guid runId, CancellationToken ct = default);
    Task StartUploadAsync(Guid runId, CancellationToken ct = default);
    Task StartUploadAsync(Guid runId, string? conflictPolicy, CancellationToken ct = default);
    void PauseRun(Guid runId);
    void ResumeRun(Guid runId);
    Task StartValidationAsync(Guid runId, CancellationToken ct = default);
    Task RetryFailedItemsAsync(Guid runId, CancellationToken ct = default);
    Task AbandonRunAsync(Guid runId, CancellationToken ct = default);
    Task CompleteCutoverAsync(Guid runId, CancellationToken ct = default);
}
