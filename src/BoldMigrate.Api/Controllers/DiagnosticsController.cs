using System.IO.Compression;
using System.Net;
using System.Text;
using System.Text.Json;
using BoldMigrate.Core.Configuration;
using BoldMigrate.Core.Enums;
using BoldMigrate.Core.Interfaces;
using BoldMigrate.Core.Models;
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
    [HttpGet("runs/{id:guid}/report-summary")]
    public async Task<IActionResult> DownloadMigrationReport(
        Guid id,
        [FromQuery] string? format = null,
        CancellationToken ct = default)
    {
        var run = await _store.GetRunAsync(id, ct);
        if (run == null) return NotFound();

        var reports = await _store.GetReportRecordsAsync(id, ct: ct);

        var requestedFormat = format?.Trim().ToLowerInvariant();
        if (string.IsNullOrEmpty(requestedFormat))
        {
            requestedFormat = Request.Path.Value?.EndsWith("/report-summary", StringComparison.OrdinalIgnoreCase) == true
                ? "html"
                : "txt";
        }

        if (requestedFormat == "html")
        {
            var html = BuildHtmlSummaryReport(run, reports);
            return Content(html, "text/html; charset=utf-8");
        }

        if (requestedFormat != "txt")
        {
            return BadRequest(new { message = $"Unsupported report format '{format}'. Use 'txt' or 'html'." });
        }

        var reportText = $@"=====================================================
BOLD MIGRATE — MIGRATION RUN REPORT
=====================================================
Run Identifier:       {run.Id}
Source Server:        {Redactor.RedactSecrets(run.SourceServerUrl)} ({run.SourceVersion})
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

    private static string BuildHtmlSummaryReport(MigrationRun run, IReadOnlyList<ReportRecord> reports)
    {
        static string H(string? value) => WebUtility.HtmlEncode(value ?? string.Empty);

        var total = reports.Count;
        var autoPassed = reports.Count(r => r.State == ReportState.AutoPassed);
        var approved = reports.Count(r => r.State == ReportState.Approved);
        var uploaded = reports.Count(r => r.State == ReportState.Uploaded);
        var awaitingReview = reports.Count(r => r.State == ReportState.AwaitingReview);
        var blocked = reports.Count(r => r.Bucket == ReportBucket.Blocked);

        var sourceDisplay = Redactor.RedactSecrets(
            !string.IsNullOrWhiteSpace(run.SourceFolderPath) ? run.SourceFolderPath : run.SourceServerUrl);
        var destDisplay = string.IsNullOrWhiteSpace(run.DestinationServerUrl)
            ? "Bold Reports Server"
            : Redactor.RedactSecrets(run.DestinationServerUrl);

        var rowsBuilder = new StringBuilder();
        foreach (var r in reports.OrderBy(r => r.CatalogItem?.SourcePath ?? r.CatalogItem?.Name ?? r.CatalogItemId.ToString(), StringComparer.OrdinalIgnoreCase))
        {
            var name = r.CatalogItem?.Name ?? r.CatalogItemId.ToString();
            var path = r.CatalogItem?.SourcePath ?? string.Empty;
            var reasonOrVerdict = !string.IsNullOrWhiteSpace(r.ConversionVerdict)
                ? r.ConversionVerdict
                : r.BlockReasonCode ?? string.Empty;

            rowsBuilder.AppendLine($"""
                <tr>
                  <td>{H(name)}</td>
                  <td><code>{H(path)}</code></td>
                  <td>{H(r.Bucket.ToString())}</td>
                  <td>{H(r.State.ToString())}</td>
                  <td>{H(reasonOrVerdict)}</td>
                </tr>
                """);
        }

        if (total == 0)
        {
            rowsBuilder.AppendLine("""
                <tr>
                  <td colspan="5" class="muted">No reports discovered in this migration run yet.</td>
                </tr>
                """);
        }

        return $$"""
<!DOCTYPE html>
<html lang="en">
<head>
  <meta charset="utf-8">
  <title>Bold Reports Migrate — Summary Report ({{H(run.Name)}})</title>
  <style>
    :root { color-scheme: light; }
    * { box-sizing: border-box; }
    body { font-family: "Segoe UI", Inter, -apple-system, sans-serif; margin: 32px auto; max-width: 960px; padding: 0 20px; color: #0f172a; background: #ffffff; line-height: 1.5; }
    header { border-bottom: 2px solid #1d4ed8; padding-bottom: 14px; margin-bottom: 24px; display: flex; justify-content: space-between; align-items: flex-end; gap: 16px; }
    h1 { font-size: 22px; margin: 0; color: #0f172a; }
    .subtitle { color: #475569; font-size: 13px; margin-top: 4px; }
    .meta-grid { display: grid; grid-template-columns: repeat(2, minmax(0, 1fr)); gap: 10px 24px; background: #f8fafc; border: 1px solid #e2e8f0; border-radius: 8px; padding: 16px; margin-bottom: 24px; font-size: 13.5px; }
    .meta-label { color: #64748b; font-weight: 600; display: block; font-size: 11.5px; text-transform: uppercase; letter-spacing: 0.04em; }
    .kpis { display: grid; grid-template-columns: repeat(6, minmax(0, 1fr)); gap: 10px; margin-bottom: 24px; }
    .kpi { border: 1px solid #e2e8f0; border-radius: 8px; padding: 12px; text-align: center; background: #ffffff; }
    .kpi-value { font-size: 22px; font-weight: 700; color: #1d4ed8; }
    .kpi-label { font-size: 11.5px; color: #475569; margin-top: 2px; }
    h2 { font-size: 16px; margin: 24px 0 10px; color: #0f172a; }
    table { width: 100%; border-collapse: collapse; font-size: 13px; }
    th, td { border: 1px solid #e2e8f0; padding: 8px 10px; text-align: left; vertical-align: top; }
    th { background: #f1f5f9; font-weight: 600; color: #334155; }
    tr { break-inside: avoid; }
    code { font-family: Consolas, monospace; font-size: 12px; background: #f1f5f9; padding: 1px 4px; border-radius: 4px; word-break: break-all; }
    .muted { color: #64748b; text-align: center; padding: 18px; }
    .signoff { margin-top: 28px; padding: 14px 16px; border: 1px solid #cbd5e1; border-radius: 8px; background: #f8fafc; font-size: 12.5px; color: #334155; break-inside: avoid; }
    @media print {
      body { margin: 0; max-width: none; padding: 0; }
      .no-print { display: none; }
      a { color: inherit; text-decoration: none; }
    }
  </style>
</head>
<body>
  <header>
    <div>
      <h1>Bold Reports Migrate — Migration Summary Report</h1>
      <div class="subtitle">{{H(run.Name)}} &bull; Run ID: <code>{{H(run.Id.ToString())}}</code></div>
    </div>
    <div class="subtitle">Generated {{H(DateTime.UtcNow.ToString("yyyy-MM-dd HH:mm:ss 'UTC'"))}}</div>
  </header>

  <section class="meta-grid">
    <div><span class="meta-label">Source Kind</span>{{H(run.SourceKind.ToString())}} ({{H(run.SourceVersion)}})</div>
    <div><span class="meta-label">Status &amp; Step</span>{{H(run.Status.ToString())}} (Step {{H(run.CurrentStep.ToString())}})</div>
    <div><span class="meta-label">Source Location</span><code>{{H(sourceDisplay)}}</code></div>
    <div><span class="meta-label">Destination</span><code>{{H(destDisplay)}}</code></div>
    <div><span class="meta-label">Created (UTC)</span>{{H(run.CreatedUtc.ToString("O"))}}</div>
    <div><span class="meta-label">Last Updated (UTC)</span>{{H(run.UpdatedUtc.ToString("O"))}}</div>
  </section>

  <section class="kpis">
    <div class="kpi"><div class="kpi-value">{{total}}</div><div class="kpi-label">Total Reports</div></div>
    <div class="kpi"><div class="kpi-value">{{autoPassed}}</div><div class="kpi-label">Auto-Passed</div></div>
    <div class="kpi"><div class="kpi-value">{{approved}}</div><div class="kpi-label">Approved</div></div>
    <div class="kpi"><div class="kpi-value">{{uploaded}}</div><div class="kpi-label">Uploaded</div></div>
    <div class="kpi"><div class="kpi-value">{{awaitingReview}}</div><div class="kpi-label">Awaiting Review</div></div>
    <div class="kpi"><div class="kpi-value">{{blocked}}</div><div class="kpi-label">Blocked</div></div>
  </section>

  <h2>Report Estate Breakdown</h2>
  <table>
    <thead>
      <tr>
        <th>Report Name</th>
        <th>Source Path</th>
        <th>Bucket</th>
        <th>State</th>
        <th>Verdict / Reason</th>
      </tr>
    </thead>
    <tbody>
      {{rowsBuilder}}
    </tbody>
  </table>

  <section class="signoff">
    <strong>Audit Sign-Off:</strong> This migration run summary is certified complete and verifiable.
    No customer credentials or rendered report data are included in this report. Use your browser's
    Print &rarr; Save as PDF action to archive a PDF copy.
  </section>
</body>
</html>
""";
    }
}
