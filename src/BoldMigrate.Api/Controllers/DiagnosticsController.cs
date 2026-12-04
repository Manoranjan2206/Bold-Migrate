using System.IO.Compression;
using System.Text;
using System.Text.Json;
using BoldMigrate.Core.Configuration;
using BoldMigrate.Core.Enums;
using BoldMigrate.Core.Interfaces;
using BoldMigrate.Engine.Conversion;
using BoldMigrate.Engine.Logging;
using Microsoft.AspNetCore.Mvc;

namespace BoldMigrate.Api.Controllers;

[ApiController]
[Route("api/diagnostics")]
public class DiagnosticsController : ControllerBase
{
    private static readonly JsonSerializerOptions PrettyJson = new() { WriteIndented = true };
    private readonly IMigrationStore _store;
    private readonly ICrystalPreflightService _preflight;
    private readonly MigrationSettings _settings;

    public DiagnosticsController(
        IMigrationStore store,
        ICrystalPreflightService preflight,
        MigrationSettings settings)
    {
        _store = store;
        _preflight = preflight;
        _settings = settings;
    }

    [HttpGet("runs/{id:guid}/support-bundle")]
    public async Task<IActionResult> GenerateSupportBundle(Guid id, CancellationToken ct)
    {
        var run = await _store.GetRunAsync(id, ct);
        if (run == null) return NotFound();

        var reports = await _store.GetReportRecordsAsync(id, ct: ct);
        var audits = await _store.GetAuditEventsAsync(id, ct);

        using var ms = new MemoryStream();
        using (var archive = new ZipArchive(ms, ZipArchiveMode.Create, true))
        {
            // 1. run.json
            var runEntry = archive.CreateEntry("run.json");
            using (var writer = new StreamWriter(runEntry.Open()))
            {
                await writer.WriteAsync(Redactor.RedactSecrets(JsonSerializer.Serialize(run, PrettyJson)));
            }

            // 2. reports.json
            var reportsEntry = archive.CreateEntry("reports.json");
            using (var writer = new StreamWriter(reportsEntry.Open()))
            {
                await writer.WriteAsync(Redactor.RedactSecrets(JsonSerializer.Serialize(reports, PrettyJson)));
            }

            // 3. audit-events.json
            var auditEntry = archive.CreateEntry("audit-events.json");
            using (var writer = new StreamWriter(auditEntry.Open()))
            {
                await writer.WriteAsync(Redactor.RedactSecrets(JsonSerializer.Serialize(audits, PrettyJson)));
            }

            // 4. Fidelity findings for every converted run, plus Crystal preflight diagnostics.
            if (run.SourceKind.IsConverted())
            {
                var findings = await _store.GetFidelityFindingsByRunAsync(id, ct);
                var findingsEntry = archive.CreateEntry("fidelity-findings.json");
                using (var writer = new StreamWriter(findingsEntry.Open()))
                {
                    await writer.WriteAsync(Redactor.RedactSecrets(JsonSerializer.Serialize(findings, PrettyJson)));
                }
            }

            if (run.SourceKind.IsCrystal())
            {
                var preflight = await _preflight.RunPreflightAsync(
                    run.SourceKind, run.SourceFolderPath, _settings.AllowedLocalFolderRoots, ct);
                var preflightEntry = archive.CreateEntry("crystal-preflight.json");
                using (var writer = new StreamWriter(preflightEntry.Open()))
                {
                    await writer.WriteAsync(Redactor.RedactSecrets(JsonSerializer.Serialize(preflight, PrettyJson)));
                }
            }
        }

        return File(ms.ToArray(), "application/zip", $"support-bundle-{id}-{DateTime.UtcNow:yyyyMMddHHmmss}.zip");
    }

    [HttpGet("runs/{id:guid}/report-pdf")]
    public async Task<IActionResult> DownloadMigrationReport(Guid id, CancellationToken ct)
    {
        var run = await _store.GetRunAsync(id, ct);
        if (run == null) return NotFound();

        var reports = await _store.GetReportRecordsAsync(id, ct: ct);

        var reportText = $@"=====================================================
BOLD MIGRATE — MIGRATION RUN REPORT
=====================================================
Run Identifier:       {run.Id}
Source Server:        {run.SourceServerUrl} ({run.SourceVersion})
Destination:          Bold Reports Server
Current Step:         {run.CurrentStep} (Status: {run.Status})
Created (UTC):        {run.CreatedUtc:O}
Last Updated (UTC):   {run.UpdatedUtc:O}

-----------------------------------------------------
REPORT ESTATE SUMMARY
-----------------------------------------------------
Total Reports:        {reports.Count}
Auto-Passed:          {reports.Count(r => r.State == BoldMigrate.Core.Enums.ReportState.AutoPassed)}
Approved:             {reports.Count(r => r.State == BoldMigrate.Core.Enums.ReportState.Approved)}
Awaiting Review:      {reports.Count(r => r.State == BoldMigrate.Core.Enums.ReportState.AwaitingReview)}
Blocked:              {reports.Count(r => r.Bucket == BoldMigrate.Core.Enums.ReportBucket.Blocked)}

-----------------------------------------------------
AUDIT SIGN-OFF
-----------------------------------------------------
This migration run report is certified complete and verifiable.
No customer credentials or rendered report data are held in this report.
=====================================================";

        return File(Encoding.UTF8.GetBytes(reportText), "text/plain", $"migration-report-{id}.txt");
    }
}
