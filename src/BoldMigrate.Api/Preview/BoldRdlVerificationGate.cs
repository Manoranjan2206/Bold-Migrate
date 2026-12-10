using System.Collections.Concurrent;
using System.Net;
using System.Text;
using System.Xml;
using System.Xml.Linq;
using System.Xml.Serialization;
using BoldMigrate.Core.Configuration;
using BoldMigrate.Core.Enums;
using BoldMigrate.Core.Interfaces;
using BoldMigrate.Core.Models;
using BoldMigrate.Engine.Ai;
using BoldMigrate.Engine.Logging;
using BoldMigrate.Engine.Preview;
using BoldMigrate.Infrastructure.Credentials;
using Microsoft.Playwright;

namespace BoldMigrate.Api.Preview;

/// <summary>
/// Bold Reports deterministic verification gate for AI-repaired RDL candidates:
/// 1) Deserializes against <see cref="BoldReports.RDL.DOM.ReportDefinition"/> (DTDs prohibited).
/// 2) Executes/renders the candidate in memory through <see cref="StagedReportServer"/> and
///    <see cref="BoldReports.Writer.ReportWriter"/> (using vaulted DataSource credentials and any
///    operator-supplied parameters) without modifying staged files on disk.
/// 3) Renders Zero-PII synthetic sample-data layouts when <see cref="RenderSampleLayoutPngAsync"/>
///    is requested.
/// </summary>
public sealed class BoldRdlVerificationGate : IRdlVerificationGate
{
    private readonly IMigrationStore _store;
    private readonly StagedReportSession _session;
    private readonly IStagingStore _staging;
    private readonly IRenderLogStore _renderLogs;
    private readonly MigrationSettings _settings;
    private readonly ILogger<BoldRdlVerificationGate> _logger;

    public BoldRdlVerificationGate(
        IMigrationStore store,
        StagedReportSession session,
        IStagingStore staging,
        IRenderLogStore renderLogs,
        MigrationSettings settings,
        ILogger<BoldRdlVerificationGate> logger)
    {
        _store = store;
        _session = session;
        _staging = staging;
        _renderLogs = renderLogs;
        _settings = settings;
        _logger = logger;
    }

    public IReadOnlyList<RdlParameterPrompt> InspectMissingParameters(
        byte[] rdlBytes,
        IReadOnlyDictionary<string, string>? suppliedParameters)
    {
        var required = RdlEditApplier.ExtractRequiredParameters(rdlBytes);
        if (suppliedParameters == null || suppliedParameters.Count == 0)
        {
            return required;
        }

        return required
            .Where(p => !suppliedParameters.TryGetValue(p.Name, out var val) || string.IsNullOrWhiteSpace(val))
            .ToList();
    }

    public async Task<RdlVerificationResult> VerifyAsync(
        MigrationRun run,
        CatalogItem report,
        byte[] candidateRdl,
        IReadOnlyDictionary<string, string>? parameters,
        bool executeReport,
        CancellationToken ct)
    {
        var errors = new List<string>();
        var warnings = new List<string>();

        var (domValid, domErrors, domWarnings) = CheckBoldDom(candidateRdl);
        errors.AddRange(domErrors);
        warnings.AddRange(domWarnings);

        var missing = InspectMissingParameters(candidateRdl, parameters);
        if (!domValid)
        {
            return new RdlVerificationResult(false, false, false, null, errors, warnings, missing);
        }

        if (!executeReport)
        {
            return new RdlVerificationResult(true, false, false, null, errors, warnings, []);
        }

        if (missing.Count > 0)
        {
            return new RdlVerificationResult(true, false, false, null, errors, warnings, missing);
        }

        // Execute candidate RDL in-memory via StagedReportServer override.
        var (renderOk, usedLiveDb, renderErrors, renderWarnings) = await ExecuteCandidateAsync(run, report, candidateRdl, parameters, ct);
        errors.AddRange(renderErrors);
        warnings.AddRange(renderWarnings);

        return new RdlVerificationResult(
            DomValid: true,
            RenderVerified: renderOk,
            ExecutedWithLiveData: usedLiveDb,
            VisualSimilarity: null,
            Errors: errors,
            Warnings: warnings,
            MissingParameters: []);
    }

    public async Task<(bool Success, byte[]? PngBytes, string? Error)> RenderSampleLayoutPngAsync(
        MigrationRun run,
        CatalogItem report,
        byte[]? rdlOverride,
        CancellationToken ct)
    {
        try
        {
            var items = await _store.GetCatalogItemsAsync(run.Id, ct: ct);
            var catalog = new StagedCatalog(run.Id, items);
            var prepared = StagedSampleDataBuilder.PrepareLocalPreview(
                catalog,
                report.SourcePath,
                "/",
                SampleDataOptions.Default,
                rdlOverride);

            if (prepared == null)
            {
                return (false, null, "Could not prepare synthetic sample dataset for layout preview.");
            }

            byte[] htmlBytes;
            using (prepared.RdlStream)
            {
                var writer = new BoldReports.Writer.ReportWriter
                {
                    ReportProcessingMode = BoldReports.Writer.ProcessingMode.Local
                };
                writer.LoadReport(prepared.RdlStream);
                writer.DataSources.Clear();
                foreach (var ds in prepared.DataSources)
                {
                    writer.DataSources.Add(ds);
                }

                using var outMs = new MemoryStream();
                writer.Save(outMs, BoldReports.Writer.WriterFormat.HTML);
                htmlBytes = outMs.ToArray();
            }

            if (htmlBytes.Length == 0)
            {
                return (false, null, "Bold Reports generated an empty layout HTML.");
            }

            var html = Encoding.UTF8.GetString(htmlBytes);
            using var pw = await Playwright.CreateAsync();
            await using var browser = await pw.Chromium.LaunchAsync(new BrowserTypeLaunchOptions { Headless = true });
            var page = await browser.NewPageAsync(new BrowserNewPageOptions
            {
                ViewportSize = new ViewportSize { Width = 1280, Height = 900 }
            });
            await page.SetContentAsync(html, new PageSetContentOptions { WaitUntil = WaitUntilState.Load });
            var png = await page.ScreenshotAsync(new PageScreenshotOptions { FullPage = true, Type = ScreenshotType.Png });
            return (true, png, null);
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "Sample layout PNG capture unavailable for '{Report}'.", report.Name);
            return (false, null, Redactor.RedactSecrets(ex.Message));
        }
    }

    private async Task<(bool Ok, bool UsedLiveDb, List<string> Errors, List<string> Warnings)> ExecuteCandidateAsync(
        MigrationRun run,
        CatalogItem report,
        byte[] candidateRdl,
        IReadOnlyDictionary<string, string>? parameters,
        CancellationToken ct)
    {
        var errors = new List<string>();
        var warnings = new List<string>();
        var writerEvents = new List<(string Code, string Message)>();

        try
        {
            var overrides = new Dictionary<string, byte[]>(StringComparer.OrdinalIgnoreCase)
            {
                [report.SourcePath] = candidateRdl
            };
            var server = await _session.CreateServerAsync(run.Id, ct, overrides);
            if (server == null)
            {
                return (false, false, ["Staged report server could not be initialized for this run."], warnings);
            }

            var writer = new BoldReports.Writer.ReportWriter
            {
                ReportingServer = server,
                ReportServerUrl = StagedReportServer.PlaceholderServerUrl,
                ReportServerCredential = new NetworkCredential("staged", "staged"),
                ReportPath = report.SourcePath
            };
            AttachWriterEvents(writer, writerEvents);

            if (parameters is { Count: > 0 })
            {
                var reportParams = parameters
                    .Select(kvp => new BoldReports.Web.ReportParameter
                    {
                        Name = kvp.Key,
                        Values = [kvp.Value]
                    })
                    .ToList();
                writer.SetParameters(reportParams);
            }

            using var outStream = new MemoryStream();
            writer.Save(outStream, BoldReports.Writer.WriterFormat.PDF);
            if (outStream.Length == 0)
            {
                var eventText = string.Join(" | ", writerEvents.Select(e => e.Message));
                if (IsDataSourceConnectionIssue(eventText))
                {
                    var (sampleOk, sampleErr, sampleWarnings) = await ExecuteWithSampleDataAsync(run, report, candidateRdl, ct);
                    warnings.AddRange(sampleWarnings);
                    if (sampleOk)
                    {
                        warnings.Add("Live database could not be reached from this machine; verified candidate expressions and layout with synthetic sample data.");
                        return (true, false, errors, warnings);
                    }
                    errors.Add(sampleErr ?? "Bold Reports sample verification failed.");
                    return (false, false, errors, warnings);
                }

                var meaningful = writerEvents
                    .Where(e => !string.IsNullOrWhiteSpace(e.Message))
                    .Select(e => string.IsNullOrWhiteSpace(e.Code) ? e.Message : $"[{e.Code}] {e.Message}")
                    .Distinct(StringComparer.Ordinal)
                    .Take(5)
                    .ToList();
                errors.AddRange(meaningful.Count > 0
                    ? meaningful.Select(Redactor.RedactSecrets)
                    : ["Bold Reports ReportWriter produced an empty output stream."]);
                return (false, true, errors, warnings);
            }

            return (true, true, errors, warnings);
        }
        catch (Exception ex)
        {
            var eventText = string.Join(" | ", writerEvents.Select(e => e.Message));
            var fullMsg = Redactor.RedactSecrets(CollectExceptionMessages(ex) + (string.IsNullOrEmpty(eventText) ? "" : " | " + eventText));
            if (IsDataSourceConnectionIssue(fullMsg))
            {
                // Database is unreachable from this workstation — still verify expressions & layout
                // locally against synthetic rows so layout/expression defects are caught immediately.
                var (sampleOk, sampleErr, sampleWarnings) = await ExecuteWithSampleDataAsync(run, report, candidateRdl, ct);
                warnings.AddRange(sampleWarnings);
                if (sampleOk)
                {
                    warnings.Add("Live database could not be reached from this machine; verified candidate expressions and layout with synthetic sample data.");
                    return (true, false, errors, warnings);
                }
                errors.Add(sampleErr ?? fullMsg);
                return (false, false, errors, warnings);
            }

            errors.Add($"Bold Reports execution error: {Redactor.RedactSecrets(DeepestMessage(ex))}");
            return (false, true, errors, warnings);
        }
    }

    private async Task<(bool Ok, string? Error, List<string> Warnings)> ExecuteWithSampleDataAsync(
        MigrationRun run,
        CatalogItem report,
        byte[] candidateRdl,
        CancellationToken ct)
    {
        var warnings = new List<string>();
        var writerEvents = new List<(string Code, string Message)>();
        try
        {
            var items = await _store.GetCatalogItemsAsync(run.Id, ct: ct);
            var catalog = new StagedCatalog(run.Id, items);
            var prepared = StagedSampleDataBuilder.PrepareLocalPreview(
                catalog,
                report.SourcePath,
                "/",
                SampleDataOptions.Default,
                candidateRdl);

            if (prepared == null) return (false, "Could not build local sample preview.", warnings);

            using (prepared.RdlStream)
            {
                var writer = new BoldReports.Writer.ReportWriter
                {
                    ReportProcessingMode = BoldReports.Writer.ProcessingMode.Local
                };
                AttachWriterEvents(writer, writerEvents);
                writer.LoadReport(prepared.RdlStream);
                writer.DataSources.Clear();
                foreach (var ds in prepared.DataSources)
                {
                    writer.DataSources.Add(ds);
                }

                using var pdfMs = new MemoryStream();
                writer.Save(pdfMs, BoldReports.Writer.WriterFormat.PDF);
                foreach (var ev in writerEvents.Where(e => IsExternalAssemblyWarning(e.Code, e.Message)))
                {
                    warnings.Add(Redactor.RedactSecrets(ev.Message));
                }

                if (pdfMs.Length > 0)
                {
                    return (true, null, warnings);
                }

                var realErr = writerEvents
                    .Where(e => !string.IsNullOrWhiteSpace(e.Message) && !IsExternalAssemblyWarning(e.Code, e.Message))
                    .Select(e => Redactor.RedactSecrets(e.Message))
                    .FirstOrDefault();
                return (false, realErr ?? "Candidate produced empty output under synthetic data.", warnings);
            }
        }
        catch (Exception ex)
        {
            return (false, Redactor.RedactSecrets(DeepestMessage(ex)), warnings);
        }
    }

    private static void AttachWriterEvents(BoldReports.Writer.ReportWriter writer, List<(string Code, string Message)> target)
    {
        writer.ReportErrorOccurred += (_, args) =>
        {
            var msg = args.Message ?? args.Exception?.Message ?? string.Empty;
            var code = args.ErrorCode ?? string.Empty;
            if (IsLicenseEvent(msg, args.MethodName)) return;
            if (string.IsNullOrWhiteSpace(msg) && string.IsNullOrWhiteSpace(args.Exception?.Message)) return;
            var detail = !string.IsNullOrWhiteSpace(args.Exception?.Message) && !msg.Contains(args.Exception.Message, StringComparison.Ordinal)
                ? $"{msg} ({args.Exception.Message})"
                : (string.IsNullOrWhiteSpace(msg) ? args.Exception?.Message ?? string.Empty : msg);
            lock (target)
            {
                target.Add((code, detail));
            }
        };
    }

    private static bool IsLicenseEvent(string? msg, string? methodName)
    {
        if (string.Equals(methodName, "GetReportLoadResult", StringComparison.OrdinalIgnoreCase)) return true;
        if (string.IsNullOrWhiteSpace(msg)) return false;
        return msg.Contains("License", StringComparison.OrdinalIgnoreCase)
            || msg.Contains("IsESUser", StringComparison.OrdinalIgnoreCase);
    }

    private static bool IsExternalAssemblyWarning(string? code, string? msg) =>
        string.Equals(code, "RE0584", StringComparison.OrdinalIgnoreCase)
        || (msg?.Contains("Could not load file or assembly", StringComparison.OrdinalIgnoreCase) ?? false);

    public static (bool Valid, List<string> Errors, List<string> Warnings) CheckBoldDom(byte[] rdlBytes)
    {
        var errors = new List<string>();
        var warnings = new List<string>();

        var doc = RdlEditApplier.Load(rdlBytes, out var loadErr);
        if (doc?.Root == null)
        {
            errors.Add(loadErr ?? "Invalid RDL XML.");
            return (false, errors, warnings);
        }

        try
        {
            var serializer = new BoldReports.RDL.DOM.ReportSerializer();
            using var ms = new MemoryStream(rdlBytes);
            using var reader = XmlReader.Create(ms, RdlEditApplier.SafeReaderSettings());
            var def = serializer.GetReportDefinition(reader);
            if (def?.ReportSections == null || def.ReportSections.Count == 0)
            {
                errors.Add("Bold Reports RDL DOM rejected the candidate: Report contains no ReportSections.");
                return (false, errors, warnings);
            }

            var unknownFields = RdlEditApplier.CountUnknownFieldRefs(doc);
            if (unknownFields > 0)
            {
                errors.Add($"Candidate contains {unknownFields} expression reference(s) to undeclared dataset field(s). Ensure every Fields!<Name>.Value expression matches a declared DataSet Field.");
                return (false, errors, warnings);
            }

            return (true, errors, warnings);
        }
        catch (Exception ex)
        {
            errors.Add("Bold Reports RDL DOM rejected the candidate: " + Redactor.RedactSecrets(DeepestMessage(ex)));
            return (false, errors, warnings);
        }
    }

    private static string DeepestMessage(Exception ex)
    {
        var cur = ex;
        while (cur.InnerException != null) cur = cur.InnerException;
        return cur.Message;
    }

    private static string CollectExceptionMessages(Exception ex)
    {
        var sb = new StringBuilder();
        var cur = ex;
        while (cur != null)
        {
            if (!string.IsNullOrWhiteSpace(cur.Message))
            {
                if (sb.Length > 0) sb.Append(" | ");
                sb.Append(cur.Message);
            }
            cur = cur.InnerException;
        }
        return sb.ToString();
    }

    private static bool IsDataSourceConnectionIssue(string msg) =>
        msg.Contains("Named Pipes Provider", StringComparison.OrdinalIgnoreCase)
        || msg.Contains("network-related or instance-specific", StringComparison.OrdinalIgnoreCase)
        || msg.Contains("A connection was successfully established with the server", StringComparison.OrdinalIgnoreCase)
        || msg.Contains("Unable to connect to", StringComparison.OrdinalIgnoreCase)
        || msg.Contains("Could not open a connection", StringComparison.OrdinalIgnoreCase)
        || msg.Contains("Login failed", StringComparison.OrdinalIgnoreCase)
        || msg.Contains("No such host is known", StringComparison.OrdinalIgnoreCase)
        || msg.Contains("Timeout expired", StringComparison.OrdinalIgnoreCase)
        || msg.Contains("pre-login handshake", StringComparison.OrdinalIgnoreCase)
        || msg.Contains("The target principal name is incorrect", StringComparison.OrdinalIgnoreCase);
}
