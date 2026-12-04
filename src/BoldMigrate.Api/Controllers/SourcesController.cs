using BoldMigrate.Core.Configuration;
using BoldMigrate.Core.Enums;
using BoldMigrate.Engine.Conversion;
using Microsoft.AspNetCore.Mvc;

namespace BoldMigrate.Api.Controllers;

[ApiController]
[Route("api/sources")]
public class SourcesController : ControllerBase
{
    private readonly ICrystalPreflightService _preflight;
    private readonly MigrationSettings _settings;

    public SourcesController(ICrystalPreflightService preflight, MigrationSettings settings)
    {
        _preflight = preflight;
        _settings = settings;
    }

    public sealed record PreflightRequest(string SourceKind, string? FolderPath = null);

    [HttpGet]
    public IActionResult ListSources()
    {
        var sources = new[]
        {
            BuildDescriptor(SourceKind.SsrsRest, "SSRS / PBIRS (REST v2.0)",
                "SQL Server Reporting Services 2017+ and Power BI Report Server via REST API v2.0.",
                SourceCapabilities.CanListFolders | SourceCapabilities.CanReadParameters |
                SourceCapabilities.CanReadPolicies | SourceCapabilities.CanListSubscriptions |
                SourceCapabilities.CanRenderSource | SourceCapabilities.CanReportModifiedUtc),
            BuildDescriptor(SourceKind.SsrsSoap, "SSRS (SOAP 2010)",
                "Legacy SQL Server Reporting Services via ReportService2010 SOAP endpoint.",
                SourceCapabilities.CanListFolders | SourceCapabilities.CanReadParameters |
                SourceCapabilities.CanReadPolicies | SourceCapabilities.CanListSubscriptions |
                SourceCapabilities.CanRenderSource | SourceCapabilities.CanReportModifiedUtc),
            BuildDescriptor(SourceKind.LocalRdlFolder, "Local RDL Folder",
                "Local directory tree containing .rdl, .rds/.rsds, and .rsd files.",
                SourceCapabilities.CanListFolders | SourceCapabilities.CanReportModifiedUtc),
            BuildDescriptor(SourceKind.CrystalFolder, "Crystal Reports (.rpt Folder)",
                "Local directory tree containing SAP Crystal Reports (.rpt) files.",
                SourceCapabilities.CanListFolders | SourceCapabilities.CanReportModifiedUtc),
            BuildDescriptor(SourceKind.CrystalUpload, "Crystal Reports (.rpt Upload)",
                "Upload one or more SAP Crystal Reports (.rpt) files directly from your browser.",
                SourceCapabilities.None),
            BuildDescriptor(SourceKind.PowerPointUpload, "PowerPoint (.pptx Upload)",
                "Upload one or more Microsoft PowerPoint decks and convert each slide to an RDL report section.",
                SourceCapabilities.None),
            BuildDescriptor(SourceKind.WordUpload, "Word (.docx Upload)",
                "Upload one or more Microsoft Word documents and convert their layout to RDL 2016.",
                SourceCapabilities.None)
        };

        return Ok(new { sources });
    }

    [HttpGet("preflight")]
    public async Task<IActionResult> RunPreflightGet(
        [FromQuery] string sourceKind = "CrystalFolder",
        [FromQuery] string? folderPath = null,
        CancellationToken ct = default)
    {
        if (!Enum.TryParse<SourceKind>(sourceKind, ignoreCase: true, out var parsedKind))
        {
            return BadRequest(new { message = $"Unknown sourceKind '{sourceKind}'." });
        }

        var report = await _preflight.RunPreflightAsync(parsedKind, folderPath, _settings.AllowedLocalFolderRoots, ct);
        return Ok(report);
    }

    [HttpPost("preflight")]
    public async Task<IActionResult> RunPreflightPost(
        [FromBody] PreflightRequest req,
        CancellationToken ct = default)
    {
        if (!Enum.TryParse<SourceKind>(req.SourceKind, ignoreCase: true, out var parsedKind))
        {
            return BadRequest(new { message = $"Unknown sourceKind '{req.SourceKind}'." });
        }

        var report = await _preflight.RunPreflightAsync(parsedKind, req.FolderPath, _settings.AllowedLocalFolderRoots, ct);
        return Ok(report);
    }

    private static object BuildDescriptor(
        SourceKind kind,
        string displayName,
        string description,
        SourceCapabilities capabilities) => new
    {
        kind = kind.ToString(),
        displayName,
        description,
        capabilities = (int)capabilities,
        canListFolders = capabilities.HasFlag(SourceCapabilities.CanListFolders),
        canReadParameters = capabilities.HasFlag(SourceCapabilities.CanReadParameters),
        canReadPolicies = capabilities.HasFlag(SourceCapabilities.CanReadPolicies),
        canListSubscriptions = capabilities.HasFlag(SourceCapabilities.CanListSubscriptions),
        canRenderSource = capabilities.HasFlag(SourceCapabilities.CanRenderSource),
        canReportModifiedUtc = capabilities.HasFlag(SourceCapabilities.CanReportModifiedUtc)
    };
}
