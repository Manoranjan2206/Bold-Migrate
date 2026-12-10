using System.IO.Compression;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using BoldMigrate.Core.Configuration;
using BoldMigrate.Core.Enums;
using BoldMigrate.Core.Interfaces;
using BoldMigrate.Engine.Ai;
using BoldMigrate.Engine.Conversion;
using BoldMigrate.Engine.Logging;

namespace BoldMigrate.Engine.Support;

/// <summary>Where the daily <c>boldmigrate-yyyyMMdd.log</c> files are written.</summary>
public sealed record SupportLogLocation(string Directory);

/// <summary>The mailed zip, plus what had to be dropped to fit.</summary>
public sealed record SupportBundle(byte[] Bytes, bool LogDropped, bool TooLarge);

/// <summary>
/// Builds the redacted zip a customer sends to support. Everything that goes in passes through
/// <see cref="Redactor.RedactSecrets"/> first, and nothing here reads a credential store.
/// </summary>
public sealed class SupportBundleBuilder
{
    private const int LogTailLines = 500;
    private const int MaxLogLineChars = 2000;
    private static readonly JsonSerializerOptions PrettyJson = new() { WriteIndented = true };

    private readonly IMigrationStore _store;
    private readonly ICrystalPreflightService _preflight;
    private readonly MigrationSettings _settings;
    private readonly SupportLogLocation? _logs;
    private readonly IStagingStore? _staging;

    public SupportBundleBuilder(
        IMigrationStore store,
        ICrystalPreflightService preflight,
        MigrationSettings settings,
        SupportLogLocation? logs = null,
        IStagingStore? staging = null)
    {
        _store = store;
        _preflight = preflight;
        _settings = settings;
        _logs = logs;
        _staging = staging;
    }

    /// <summary>The diagnostics download: the run's own records, or <c>null</c> when the run does not exist.</summary>
    public async Task<byte[]?> BuildRunBundleAsync(Guid runId, CancellationToken ct)
    {
        using var ms = new MemoryStream();
        using (var archive = new ZipArchive(ms, ZipArchiveMode.Create, leaveOpen: true))
        {
            if (!await AddRunFilesAsync(archive, runId, ct).ConfigureAwait(false)) return null;
        }

        return ms.ToArray();
    }

    /// <summary>
    /// The mailed bundle. When it is over <see cref="SupportMailDefaults.MaxAttachmentBytes"/> the
    /// log is dropped first, since it is the part most likely to be large; if it is still too big
    /// the caller is told rather than sending something the mailbox would bounce.
    /// </summary>
    public async Task<SupportBundle> BuildSupportBundleAsync(SupportRequest request, string appVersion, CancellationToken ct)
    {
        var bytes = await BuildOnceAsync(request, appVersion, request.IncludeLog, ct).ConfigureAwait(false);
        var droppedLog = false;

        if (bytes.Length > SupportMailDefaults.MaxAttachmentBytes && request.IncludeLog)
        {
            bytes = await BuildOnceAsync(request, appVersion, includeLog: false, ct).ConfigureAwait(false);
            droppedLog = true;
        }

        return new SupportBundle(bytes, droppedLog, bytes.Length > SupportMailDefaults.MaxAttachmentBytes);
    }

    private async Task<byte[]> BuildOnceAsync(SupportRequest request, string appVersion, bool includeLog, CancellationToken ct)
    {
        using var ms = new MemoryStream();
        using (var archive = new ZipArchive(ms, ZipArchiveMode.Create, leaveOpen: true))
        {
            await WriteEntryAsync(archive, "request.txt", BuildRequestText(request, appVersion), ct).ConfigureAwait(false);

            if (request.IncludeRunDetails && request.RunId is { } runId)
            {
                await AddRunFilesAsync(archive, runId, ct).ConfigureAwait(false);
            }

            if (request.IncludeAiTranscript && request.RunId is { } escRunId && request.EscalationReportId is { } escReportId)
            {
                await AddAiEscalationFilesAsync(archive, escRunId, escReportId, ct).ConfigureAwait(false);
            }

            if (request.IncludeSettings)
            {
                // MigrationSettings holds options only; the redactor still runs in case a path or URL carries a secret.
                await WriteEntryAsync(
                    archive,
                    "settings.json",
                    Redactor.RedactSecrets(JsonSerializer.Serialize(_settings, PrettyJson)),
                    ct).ConfigureAwait(false);
            }

            if (includeLog)
            {
                var tail = ReadLogTail();
                if (tail.Length > 0)
                {
                    await WriteEntryAsync(archive, "log-tail.txt", tail, ct).ConfigureAwait(false);
                }
            }
        }

        return ms.ToArray();
    }

    private static string BuildRequestText(SupportRequest request, string appVersion)
    {
        var sb = new StringBuilder();
        sb.AppendLine("Bold Reports Migrate support request");
        sb.AppendLine($"Created (UTC):  {DateTime.UtcNow:O}");
        sb.AppendLine($"App version:    {appVersion}");
        sb.AppendLine($"OS:             {RuntimeInformation.OSDescription}");
        sb.AppendLine($".NET:           {RuntimeInformation.FrameworkDescription}");
        sb.AppendLine($"Run id:         {(request.RunId?.ToString() ?? "(none)")}");
        sb.AppendLine($"Reply to:       {(string.IsNullOrWhiteSpace(request.ReplyTo) ? "(the sender of this e-mail)" : request.ReplyTo)}");
        sb.AppendLine();
        sb.AppendLine("What happened");
        sb.AppendLine("-------------");
        sb.AppendLine(Redactor.RedactSecrets(request.Description));
        return sb.ToString();
    }

    private async Task<bool> AddRunFilesAsync(ZipArchive archive, Guid runId, CancellationToken ct)
    {
        var run = await _store.GetRunAsync(runId, ct).ConfigureAwait(false);
        if (run == null) return false;

        var reports = await _store.GetReportRecordsAsync(runId, ct: ct).ConfigureAwait(false);
        var audits = await _store.GetAuditEventsAsync(runId, ct).ConfigureAwait(false);

        await WriteEntryAsync(archive, "run.json", Redactor.RedactSecrets(JsonSerializer.Serialize(run, PrettyJson)), ct).ConfigureAwait(false);
        await WriteEntryAsync(archive, "reports.json", Redactor.RedactSecrets(JsonSerializer.Serialize(reports, PrettyJson)), ct).ConfigureAwait(false);
        await WriteEntryAsync(archive, "audit-events.json", Redactor.RedactSecrets(JsonSerializer.Serialize(audits, PrettyJson)), ct).ConfigureAwait(false);

        // Fidelity findings for every converted run, plus Crystal preflight diagnostics.
        if (run.SourceKind.IsConverted())
        {
            var findings = await _store.GetFidelityFindingsByRunAsync(runId, ct).ConfigureAwait(false);
            await WriteEntryAsync(archive, "fidelity-findings.json", Redactor.RedactSecrets(JsonSerializer.Serialize(findings, PrettyJson)), ct).ConfigureAwait(false);
        }

        if (run.SourceKind.IsCrystal())
        {
            var preflight = await _preflight.RunPreflightAsync(
                run.SourceKind, run.SourceFolderPath, _settings.AllowedLocalFolderRoots, ct).ConfigureAwait(false);
            await WriteEntryAsync(archive, "crystal-preflight.json", Redactor.RedactSecrets(JsonSerializer.Serialize(preflight, PrettyJson)), ct).ConfigureAwait(false);
        }

        return true;
    }

    /// <summary>The last lines of the newest log files, redacted. The files are being written, so they are opened shared.</summary>
    private string ReadLogTail()
    {
        if (_logs == null || !Directory.Exists(_logs.Directory)) return string.Empty;

        try
        {
            var files = new DirectoryInfo(_logs.Directory)
                .GetFiles("boldmigrate-*.log")
                .OrderBy(f => f.Name, StringComparer.OrdinalIgnoreCase)
                .TakeLast(3)
                .ToList();

            var tail = new Queue<string>(LogTailLines + 1);
            foreach (var file in files)
            {
                using var stream = new FileStream(file.FullName, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                using var reader = new StreamReader(stream, Encoding.UTF8);
                string? line;
                while ((line = reader.ReadLine()) != null)
                {
                    if (line.Length > MaxLogLineChars) line = line[..MaxLogLineChars] + " …[truncated]";
                    tail.Enqueue(line);
                    if (tail.Count > LogTailLines) tail.Dequeue();
                }
            }

            return Redactor.RedactSecrets(string.Join(Environment.NewLine, tail));
        }
        catch (IOException)
        {
            return string.Empty;
        }
        catch (UnauthorizedAccessException)
        {
            return string.Empty;
        }
    }

    private async Task AddAiEscalationFilesAsync(ZipArchive archive, Guid runId, Guid reportId, CancellationToken ct)
    {
        if (_staging == null) return;

        var escPath = Path.Combine(_staging.GetRunStagingPath(runId), AiRdlRestructurer.FolderName, $"{reportId:N}.escalation.json");
        if (!File.Exists(escPath)) return;

        try
        {
            var raw = await File.ReadAllTextAsync(escPath, ct).ConfigureAwait(false);
            var escalation = JsonSerializer.Deserialize<AiRdlRestructurer.AiEscalationRecord>(raw, new JsonSerializerOptions
            {
                PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
                PropertyNameCaseInsensitive = true
            });
            if (escalation == null) return;

            var md = BuildEscalationTranscriptMarkdown(escalation);
            await WriteEntryAsync(archive, "ai-escalation-transcript.md", Redactor.RedactSecrets(md), ct).ConfigureAwait(false);

            var attemptsOnly = JsonSerializer.Serialize(new
            {
                escalation.RunId,
                escalation.ReportId,
                escalation.ReportName,
                escalation.ReportPath,
                escalation.SourceKind,
                escalation.BlockReasonCode,
                escalation.ProviderId,
                escalation.Model,
                escalation.IssueSummary,
                escalation.RuntimeErrors,
                escalation.FidelityIssues,
                escalation.Attempts,
                escalation.CreatedUtc
            }, PrettyJson);
            await WriteEntryAsync(archive, "ai-attempts.json", Redactor.RedactSecrets(attemptsOnly), ct).ConfigureAwait(false);

            if (!string.IsNullOrWhiteSpace(escalation.OriginalRdlRedacted))
            {
                await WriteEntryAsync(archive, "ai-original-redacted.rdl", Redactor.RedactSecrets(escalation.OriginalRdlRedacted), ct).ConfigureAwait(false);
            }
            if (!string.IsNullOrWhiteSpace(escalation.LastCandidateRdlRedacted))
            {
                await WriteEntryAsync(archive, "ai-last-candidate-redacted.rdl", Redactor.RedactSecrets(escalation.LastCandidateRdlRedacted), ct).ConfigureAwait(false);
            }
        }
        catch (Exception ex) when (ex is IOException or JsonException)
        {
            // Never fail the support bundle if an escalation artifact is partially written.
        }
    }

    private static string BuildEscalationTranscriptMarkdown(AiRdlRestructurer.AiEscalationRecord esc)
    {
        var sb = new StringBuilder();
        sb.AppendLine($"# AI Repair Escalation Transcript — {esc.ReportName}");
        sb.AppendLine();
        sb.AppendLine($"- **Report Path:** `{esc.ReportPath}`");
        sb.AppendLine($"- **Source Kind:** {esc.SourceKind}");
        if (!string.IsNullOrWhiteSpace(esc.BlockReasonCode))
            sb.AppendLine($"- **Compatibility / Rule Code:** `{esc.BlockReasonCode}`");
        sb.AppendLine($"- **AI Provider / Model:** `{esc.ProviderId}` / `{esc.Model}`");
        sb.AppendLine($"- **Created (UTC):** {esc.CreatedUtc:O}");
        sb.AppendLine($"- **Summary:** {esc.IssueSummary}");
        sb.AppendLine();

        if (esc.RuntimeErrors.Count > 0)
        {
            sb.AppendLine("## Runtime & Validation Errors");
            foreach (var err in esc.RuntimeErrors) sb.AppendLine($"- {err}");
            sb.AppendLine();
        }

        if (esc.FidelityIssues.Count > 0)
        {
            sb.AppendLine("## Fidelity Findings");
            foreach (var f in esc.FidelityIssues) sb.AppendLine($"- {f}");
            sb.AppendLine();
        }

        sb.AppendLine("## AI Attempts (Questions, Answers & Verification Outcomes)");
        foreach (var a in esc.Attempts)
        {
            sb.AppendLine();
            sb.AppendLine($"### Attempt {a.AttemptNumber} ({a.DurationMs} ms, tokens: {a.InputTokens?.ToString() ?? "?"} in / {a.OutputTokens?.ToString() ?? "?"} out)");
            sb.AppendLine($"- **Question Summary:** {a.QuestionSummary}");
            sb.AppendLine($"- **AI Summary (Answer):** {a.AiSummary}");
            sb.AppendLine($"- **DOM Valid:** {a.DomValid} | **Render Verified:** {a.RenderVerified} | **Passed:** {a.VerificationPassed}");
            if (a.EditOutcomes.Count > 0)
            {
                sb.AppendLine("- **Proposed Edits:**");
                foreach (var e in a.EditOutcomes)
                {
                    var state = e.Applied ? "APPLIED" : $"SKIPPED ({e.Message})";
                    sb.AppendLine($"  - [{e.Operation}] `{e.Target}` -> {state}: {e.Reason}");
                }
            }
            if (a.VerificationErrors.Count > 0)
            {
                sb.AppendLine("- **Verification Errors:**");
                foreach (var ve in a.VerificationErrors) sb.AppendLine($"  - {ve}");
            }
            if (!string.IsNullOrWhiteSpace(a.MaskedPromptSent))
            {
                sb.AppendLine();
                sb.AppendLine("#### Question (Redacted & Privacy-Masked Prompt Sent)");
                sb.AppendLine("```text");
                sb.AppendLine(a.MaskedPromptSent);
                sb.AppendLine("```");
            }
            if (!string.IsNullOrWhiteSpace(a.RawAnswerJson))
            {
                sb.AppendLine();
                sb.AppendLine("#### Answer (Raw JSON Plan)");
                sb.AppendLine("```json");
                sb.AppendLine(a.RawAnswerJson);
                sb.AppendLine("```");
            }
        }
        return sb.ToString();
    }

    private static async Task WriteEntryAsync(ZipArchive archive, string name, string text, CancellationToken ct)
    {
        var entry = archive.CreateEntry(name, CompressionLevel.Optimal);
        await using var writer = new StreamWriter(entry.Open(), new UTF8Encoding(false));
        await writer.WriteAsync(text.AsMemory(), ct).ConfigureAwait(false);
    }
}
