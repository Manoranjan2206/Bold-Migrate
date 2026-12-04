using System.Globalization;
using System.IO.Compression;
using System.Net;
using System.Text;
using System.Text.Json;
using BoldMigrate.Core.Enums;
using BoldMigrate.Core.Interfaces;
using BoldMigrate.Core.Models;
using BoldMigrate.Engine.Logging;

namespace BoldMigrate.Engine.Conversion;

public sealed record CrystalExportPayload(byte[] Bytes, string ContentType, string DownloadFileName);

/// <summary>
/// Generates sanitized run-level Crystal export artifacts on demand:
/// fidelity.csv, summary.csv, summary.html, inventory.csv, item-results.json, converted-rdl.zip.
/// </summary>
public class CrystalExportService
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        WriteIndented = true
    };

    public async Task<CrystalExportPayload?> ExportAsync(
        IMigrationStore store,
        IStagingStore staging,
        Guid runId,
        string exportName,
        CancellationToken ct = default)
    {
        var run = await store.GetRunAsync(runId, ct);
        if (run == null) return null;

        var normalized = (exportName ?? string.Empty).Trim().ToLowerInvariant();
        return normalized switch
        {
            "fidelity.csv" => new CrystalExportPayload(
                await BuildFidelityCsvAsync(store, runId, ct),
                "text/csv; charset=utf-8",
                $"crystal-fidelity-{runId:N}.csv"),

            "summary.csv" => new CrystalExportPayload(
                await BuildSummaryCsvAsync(store, runId, ct),
                "text/csv; charset=utf-8",
                $"crystal-summary-{runId:N}.csv"),

            "summary.html" => new CrystalExportPayload(
                await BuildSummaryHtmlAsync(store, run, ct),
                "text/html; charset=utf-8",
                $"crystal-summary-{runId:N}.html"),

            "inventory.csv" => new CrystalExportPayload(
                await BuildInventoryCsvAsync(store, runId, ct),
                "text/csv; charset=utf-8",
                $"crystal-inventory-{runId:N}.csv"),

            "item-results.json" => new CrystalExportPayload(
                await BuildItemResultsJsonAsync(store, run, ct),
                "application/json; charset=utf-8",
                $"crystal-item-results-{runId:N}.json"),

            "converted-rdl.zip" => new CrystalExportPayload(
                await BuildConvertedRdlZipAsync(store, staging, runId, ct),
                "application/zip",
                $"converted-rdl-{runId:N}.zip"),

            _ => null
        };
    }

    private static async Task<byte[]> BuildFidelityCsvAsync(IMigrationStore store, Guid runId, CancellationToken ct)
    {
        var items = (await store.GetCatalogItemsAsync(runId, ItemType.Report, ct)).ToDictionary(i => i.Id);
        var findings = await store.GetFidelityFindingsByRunAsync(runId, ct);

        var sb = new StringBuilder();
        sb.AppendLine("ReportName,Path,Construct,Status,Detail,ArticleUrl,SourceExcerpt");
        foreach (var f in findings)
        {
            var rptName = items.TryGetValue(f.CatalogItemId, out var item) ? item.Name : f.CatalogItemId.ToString("N");
            sb.AppendLine(string.Join(",",
                Csv(rptName),
                Csv(f.Path),
                Csv(f.Construct),
                Csv(f.Status.ToString()),
                Csv(Redactor.RedactSecrets(f.Detail)),
                Csv(f.ArticleUrl ?? string.Empty),
                Csv(Redactor.RedactSecrets(f.SourceExcerpt))));
        }

        return new UTF8Encoding(encoderShouldEmitUTF8Identifier: true).GetBytes(sb.ToString());
    }

    private static async Task<byte[]> BuildSummaryCsvAsync(IMigrationStore store, Guid runId, CancellationToken ct)
    {
        var items = (await store.GetCatalogItemsAsync(runId, ItemType.Report, ct)).ToDictionary(i => i.Id);
        var records = await store.GetReportRecordsAsync(runId, ct: ct);

        var sb = new StringBuilder();
        sb.AppendLine("Name,SourcePath,SourceFormat,State,Bucket,Outcome,Verdict,ConversionRate,MappingRate,ExpressionRate,DesignRate,PreviewRate,Mapped,Approximated,NoEquivalent,Unmapped,NotApplicable,Summary");
        foreach (var r in records.OrderBy(r => items.TryGetValue(r.CatalogItemId, out var it) ? it.SourcePath : string.Empty, StringComparer.OrdinalIgnoreCase))
        {
            items.TryGetValue(r.CatalogItemId, out var item);
            sb.AppendLine(string.Join(",",
                Csv(item?.Name ?? string.Empty),
                Csv(item?.SourcePath ?? string.Empty),
                Csv(item?.SourceFormat.ToString() ?? "Unknown"),
                Csv(r.State.ToString()),
                Csv(r.Bucket.ToString()),
                Csv(r.ConversionOutcome ?? string.Empty),
                Csv(r.ConversionVerdict ?? string.Empty),
                F(r.ConversionRate),
                F(r.MappingRate),
                F(r.ExpressionRate),
                F(r.DesignRate),
                F(r.PreviewRate),
                r.FidelityMapped.ToString(CultureInfo.InvariantCulture),
                r.FidelityApproximated.ToString(CultureInfo.InvariantCulture),
                r.FidelityNoEquivalent.ToString(CultureInfo.InvariantCulture),
                r.FidelityUnmapped.ToString(CultureInfo.InvariantCulture),
                r.FidelityNotApplicable.ToString(CultureInfo.InvariantCulture),
                Csv(Redactor.RedactSecrets(r.ConversionSummary))));
        }

        return new UTF8Encoding(encoderShouldEmitUTF8Identifier: true).GetBytes(sb.ToString());
    }

    /// <summary>
    /// The export package is shared by every converted source kind (Crystal, PowerPoint, Word),
    /// so the document title names the source the run actually came from.
    /// </summary>
    private static string SummaryTitleFor(SourceKind sourceKind) => sourceKind switch
    {
        SourceKind.PowerPointUpload => "PowerPoint Migration Summary",
        SourceKind.WordUpload => "Word Migration Summary",
        SourceKind.CrystalFolder or SourceKind.CrystalUpload => "Crystal Migration Summary",
        _ => "Migration Summary"
    };

    private static async Task<byte[]> BuildSummaryHtmlAsync(IMigrationStore store, MigrationRun run, CancellationToken ct)
    {
        var items = (await store.GetCatalogItemsAsync(run.Id, ItemType.Report, ct)).ToDictionary(i => i.Id);
        var records = await store.GetReportRecordsAsync(run.Id, ct: ct);

        static string E(string? s) => WebUtility.HtmlEncode(Redactor.RedactSecrets(s));

        var sb = new StringBuilder();
        sb.Append("<!doctype html><html lang=\"en\"><head><meta charset=\"utf-8\"><title>")
          .Append(E(run.Name)).Append(" — ").Append(E(SummaryTitleFor(run.SourceKind))).Append("</title>")
          .Append("<style>body{font:14px/1.45 'Segoe UI',system-ui,sans-serif;margin:24px;color:#1d2430}table{border-collapse:collapse;width:100%;margin-top:14px}th,td{border:1px solid #d9dee6;padding:6px 8px;text-align:left}th{background:#f5f7fa}</style>")
          .Append("</head><body><h1>").Append(E(run.Name)).Append("</h1>")
          .Append("<p>Source: ").Append(E(run.SourceKind.ToString())).Append(" &middot; ").Append(E(run.SourceFolderPath ?? run.SourceServerUrl)).Append("</p>")
          .Append("<table><tr><th>Report</th><th>State</th><th>Bucket</th><th>Verdict</th><th>Rate %</th><th>Mapped</th><th>Approx</th><th>NoEquiv</th><th>Unmapped</th><th>Summary</th></tr>");

        foreach (var r in records.OrderBy(r => items.TryGetValue(r.CatalogItemId, out var it) ? it.Name : string.Empty, StringComparer.OrdinalIgnoreCase))
        {
            items.TryGetValue(r.CatalogItemId, out var item);
            sb.Append("<tr><td>").Append(E(item?.Name ?? r.CatalogItemId.ToString("N"))).Append("</td>")
              .Append("<td>").Append(E(r.State.ToString())).Append("</td>")
              .Append("<td>").Append(E(r.Bucket.ToString())).Append("</td>")
              .Append("<td>").Append(E(r.ConversionVerdict ?? "-")).Append("</td>")
              .Append("<td>").Append(E(r.ConversionRate?.ToString("0.##", CultureInfo.InvariantCulture) ?? "-")).Append("</td>")
              .Append("<td>").Append(r.FidelityMapped).Append("</td>")
              .Append("<td>").Append(r.FidelityApproximated).Append("</td>")
              .Append("<td>").Append(r.FidelityNoEquivalent).Append("</td>")
              .Append("<td>").Append(r.FidelityUnmapped).Append("</td>")
              .Append("<td>").Append(E(r.ConversionSummary)).Append("</td></tr>");
        }

        sb.Append("</table></body></html>");
        return Encoding.UTF8.GetBytes(sb.ToString());
    }

    private static async Task<byte[]> BuildInventoryCsvAsync(IMigrationStore store, Guid runId, CancellationToken ct)
    {
        var items = await store.GetCatalogItemsAsync(runId, null, ct);

        var sb = new StringBuilder();
        sb.AppendLine("Id,ItemType,SourceFormat,Name,SourcePath,ConvertedRelativePath,SizeBytes,SourceContentHash,Hash,ModifiedUtc");
        foreach (var i in items.OrderBy(x => x.SourcePath, StringComparer.OrdinalIgnoreCase))
        {
            sb.AppendLine(string.Join(",",
                Csv(i.Id.ToString()),
                Csv(i.ItemType.ToString()),
                Csv(i.SourceFormat.ToString()),
                Csv(i.Name),
                Csv(i.SourcePath),
                Csv(i.ConvertedRelativePath ?? string.Empty),
                i.SizeBytes.ToString(CultureInfo.InvariantCulture),
                Csv(i.SourceContentHash ?? string.Empty),
                Csv(i.Hash ?? string.Empty),
                Csv(i.ModifiedUtc.ToString("O", CultureInfo.InvariantCulture))));
        }

        return new UTF8Encoding(encoderShouldEmitUTF8Identifier: true).GetBytes(sb.ToString());
    }

    private static async Task<byte[]> BuildItemResultsJsonAsync(IMigrationStore store, MigrationRun run, CancellationToken ct)
    {
        var items = (await store.GetCatalogItemsAsync(run.Id, ItemType.Report, ct)).ToDictionary(i => i.Id);
        var records = await store.GetReportRecordsAsync(run.Id, ct: ct);
        var findings = (await store.GetFidelityFindingsByRunAsync(run.Id, ct)).GroupBy(f => f.CatalogItemId)
            .ToDictionary(g => g.Key, g => g.ToList());
        var artifacts = (await store.GetConversionArtifactsByRunAsync(run.Id, ct)).GroupBy(a => a.CatalogItemId)
            .ToDictionary(g => g.Key, g => g.ToList());

        var payload = records.Select(r =>
        {
            items.TryGetValue(r.CatalogItemId, out var item);
            findings.TryGetValue(r.CatalogItemId, out var fList);
            artifacts.TryGetValue(r.CatalogItemId, out var aList);

            return new
            {
                id = r.CatalogItemId,
                name = item?.Name ?? string.Empty,
                sourcePath = item?.SourcePath ?? string.Empty,
                sourceFormat = item?.SourceFormat.ToString() ?? "Unknown",
                convertedRelativePath = item?.ConvertedRelativePath,
                state = r.State.ToString(),
                bucket = r.Bucket.ToString(),
                blockReasonCode = r.BlockReasonCode,
                outcome = r.ConversionOutcome,
                verdict = r.ConversionVerdict,
                conversionRate = r.ConversionRate,
                mappingRate = r.MappingRate,
                expressionRate = r.ExpressionRate,
                designRate = r.DesignRate,
                previewRate = r.PreviewRate,
                summary = Redactor.RedactSecrets(r.ConversionSummary),
                fidelity = new
                {
                    mapped = r.FidelityMapped,
                    approximated = r.FidelityApproximated,
                    noEquivalent = r.FidelityNoEquivalent,
                    unmapped = r.FidelityUnmapped,
                    notApplicable = r.FidelityNotApplicable
                },
                findingsCount = fList?.Count ?? 0,
                artifacts = (aList ?? []).Select(a => new { a.Kind, a.RelativePath, a.SizeBytes })
            };
        }).ToList();

        return Encoding.UTF8.GetBytes(JsonSerializer.Serialize(payload, JsonOptions));
    }

    private static async Task<byte[]> BuildConvertedRdlZipAsync(
        IMigrationStore store,
        IStagingStore staging,
        Guid runId,
        CancellationToken ct)
    {
        var reports = await store.GetCatalogItemsAsync(runId, ItemType.Report, ct);
        var runStaging = Path.GetFullPath(staging.GetRunStagingPath(runId));
        var stagingPrefix = runStaging.TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
        var usedEntries = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        using var ms = new MemoryStream();
        using (var archive = new ZipArchive(ms, ZipArchiveMode.Create, leaveOpen: true))
        {
            foreach (var rpt in reports)
            {
                ct.ThrowIfCancellationRequested();
                if (string.IsNullOrWhiteSpace(rpt.StagedFilePath) || !File.Exists(rpt.StagedFilePath)) continue;
                if (rpt.StagedFilePath.EndsWith(".rpt", StringComparison.OrdinalIgnoreCase)) continue;

                var full = Path.GetFullPath(rpt.StagedFilePath);
                if (!full.StartsWith(stagingPrefix, StringComparison.OrdinalIgnoreCase)) continue;

                var entryName = !string.IsNullOrWhiteSpace(rpt.ConvertedRelativePath)
                    ? rpt.ConvertedRelativePath.Replace('\\', '/').TrimStart('/')
                    : (rpt.SourcePath.TrimStart('/') + (rpt.SourcePath.EndsWith(".rdl", StringComparison.OrdinalIgnoreCase) ? "" : ".rdl"));

                if (!usedEntries.Add(entryName))
                {
                    entryName = $"{rpt.Id:N}-{entryName}";
                }

                var entry = archive.CreateEntry(entryName);
                await using var entryStream = entry.Open();
                var bytes = await File.ReadAllBytesAsync(full, ct);
                await entryStream.WriteAsync(bytes, ct);
            }
        }

        return ms.ToArray();
    }

    private static string Csv(string? value)
    {
        var safe = value ?? string.Empty;
        return "\"" + safe.Replace("\"", "\"\"") + "\"";
    }

    private static string F(double? value) =>
        value.HasValue ? value.Value.ToString("0.##", CultureInfo.InvariantCulture) : string.Empty;
}
