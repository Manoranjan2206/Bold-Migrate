using BoldMigrate.Core.Enums;
using BoldMigrate.Engine.Conversion;
using Microsoft.AspNetCore.Mvc;

namespace BoldMigrate.Api.Controllers;

/// <summary>
/// What this deployment can actually do (ADR-009).
///
/// <see cref="SourcesController.ListSources"/> describes every source kind the build knows about;
/// that is a different question from whether the converter behind it is deployed. The desktop base
/// install ships without the Crystal worker, so the console must hide that entry point rather than
/// let an operator walk into a CRY-001 dead end — and must light it up again, with no new release,
/// once the Crystal add-on drops its worker next to the app.
/// </summary>
[ApiController]
[Route("api/capabilities")]
public class CapabilitiesController : ControllerBase
{
    private readonly CrystalWorkerLocator _crystal;
    private readonly OfficeWorkerLocator _office;

    public CapabilitiesController(CrystalWorkerLocator crystal, OfficeWorkerLocator office)
    {
        _crystal = crystal;
        _office = office;
    }

    [HttpGet]
    public IActionResult Get()
    {
        var crystalPaths = SafeLocate(() => _crystal.Locate());
        var officePaths = SafeLocate(() => _office.Locate());

        var crystalInstalled = crystalPaths?.HasAnyWorker == true;
        var wordInstalled = !string.IsNullOrEmpty(officePaths?.WordExePath);
        var pptInstalled = !string.IsNullOrEmpty(officePaths?.PptExePath);

        var sourceKinds = new[]
        {
            Descriptor(SourceKind.SsrsRest, true, null, null),
            Descriptor(SourceKind.SsrsSoap, true, null, null),
            Descriptor(SourceKind.LocalRdlFolder, true, null, null),
            Descriptor(SourceKind.CrystalFolder, crystalInstalled, "CRY-001", "Crystal Reports Converter"),
            Descriptor(SourceKind.CrystalUpload, crystalInstalled, "CRY-001", "Crystal Reports Converter"),
            Descriptor(SourceKind.WordUpload, wordInstalled, "OFC-004", null),
            Descriptor(SourceKind.PowerPointUpload, pptInstalled, "OFC-004", null)
        };

        return Ok(new
        {
            host = new
            {
                mode = IsDesktopHost ? "desktop" : "web",
                platform = OperatingSystem.IsWindows() ? "windows" : "other",
                version = typeof(CapabilitiesController).Assembly.GetName().Version?.ToString() ?? "0.0.0"
            },
            sourceKinds,
            crystal = new
            {
                installed = crystalInstalled,
                // Crystal needs Windows for crpe32.dll regardless of whether a worker is deployed.
                supportedOnThisOs = OperatingSystem.IsWindows(),
                x64 = !string.IsNullOrEmpty(crystalPaths?.X64ExePath),
                x86 = !string.IsNullOrEmpty(crystalPaths?.X86ExePath),
                discoverySource = crystalPaths?.DiscoverySource
            },
            office = new
            {
                word = wordInstalled,
                powerPoint = pptInstalled,
                discoverySource = officePaths?.DiscoverySource
            }
        });
    }

    private bool IsDesktopHost =>
        string.Equals(Environment.GetEnvironmentVariable("BOLDMIGRATE_HOST_MODE"), "desktop",
            StringComparison.OrdinalIgnoreCase);

    private static object Descriptor(SourceKind kind, bool installed, string? reason, string? addOn) => new
    {
        kind = kind.ToString(),
        installed,
        reason = installed ? null : reason,
        addOn = installed ? null : addOn
    };

    /// <summary>
    /// Locating a worker touches the file system across several candidate directories. A failure
    /// there must read as "not installed", never as a 500 that blanks the console's whole hub.
    /// </summary>
    private static T? SafeLocate<T>(Func<T?> locate) where T : class
    {
        try
        {
            return locate();
        }
        catch (IOException)
        {
            return null;
        }
        catch (UnauthorizedAccessException)
        {
            return null;
        }
    }
}
