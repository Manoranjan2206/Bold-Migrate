# Bold Reports Migrate — Developer Onboarding & Engineering Guide

## 1. Prerequisites

- **.NET 10 SDK** (`net10.0`) — required for `Core`, `Infrastructure`, `Engine`, `Api`, and all `.Tests` projects.
- **.NET 8+ Desktop / ASP.NET Core Runtime** (with `RollForward=LatestMajor`) — required to execute `BoldDesignerHost.exe` and `RptToRdlAi.exe` (`net8.0`).
- **Windows Targeting & `.NET Framework 4.8` Reference Assemblies:** `Microsoft.NETFramework.ReferenceAssemblies.net48` (`1.0.3`, automatically restored by NuGet) plus `<EnableWindowsTargeting>true</EnableWindowsTargeting>` allow building `BoldMigrate.Crystal.Engine` and `net48` Crystal worker/tools cleanly with the .NET SDK.
- **SAP Crystal Reports Runtime `13.0.x` (Windows only):** Executing live `.rpt` extraction or running `CrystalPreview.exe` requires SAP Crystal Reports Runtime (`CRRuntime_64bit` or `CRRuntime_32bit`) installed into the Windows `.NET Framework` GAC alongside native `crpe32.dll`.
- **PowerShell 5.1+** or `pwsh` (optional Playwright Chromium installer / standalone SSRS PowerShell script).
- **Docker Desktop** (optional, for Linux container builds).

---

## 2. Build, Run, and Test

```powershell
# Restore & build the full solution (builds net10.0, netstandard2.0, net8.0 tools, and x64 Crystal worker/tools)
dotnet build BoldMigrate.slnx

# Build the x86 Crystal worker & x86 tools (Windows — needed to support 32-bit CRRuntime hosts)
dotnet build src/BoldMigrate.Workers.Crystal/BoldMigrate.Workers.Crystal.csproj --configuration Release -p:Platform=x86
dotnet build src/BoldMigrate.Crystal.Tools/BoldRender/BoldRender.csproj --configuration Release -p:Platform=x86
dotnet build src/BoldMigrate.Crystal.Tools/CrystalPreview/CrystalPreview.csproj --configuration Release -p:Platform=x86

# Run all 5 test projects (587 tests total on Windows: 155 Core + 104 Engine + 12 Api + 229 Crystal.Engine + 87 Crystal.Worker)
dotnet test BoldMigrate.slnx

# Run individual test suites
dotnet test tests/BoldMigrate.Core.Tests/BoldMigrate.Core.Tests.csproj
dotnet test tests/BoldMigrate.Engine.Tests/BoldMigrate.Engine.Tests.csproj
dotnet test tests/BoldMigrate.Api.Tests/BoldMigrate.Api.Tests.csproj
dotnet test tests/BoldMigrate.Crystal.Engine.Tests/BoldMigrate.Crystal.Engine.Tests.csproj
dotnet test tests/BoldMigrate.Crystal.Worker.Tests/BoldMigrate.Crystal.Worker.Tests.csproj

# Launch the web application locally
dotnet run --project src/BoldMigrate.Api/BoldMigrate.Api.csproj --urls http://localhost:5000
```

> **Note on Linux CI:** `net48` Crystal tests require Windows; on `ubuntu-latest` CI runs `Core.Tests`, `Engine.Tests`, and `Api.Tests`. Building `BoldMigrate.Api` copies already-built worker artifacts from `src/BoldMigrate.Workers.Crystal/bin/<Configuration>/` into `crystal-worker/` (`CopyCrystalWorkerIfBuilt`). Build `Workers.Crystal` first (or rely on full solution build order) so `crystal-worker/` stays fresh.

---

## 3. Architectural Boundaries & Conventions

### Project Dependency DAG

| Layer / Project | Target | Direct Dependencies | Notes |
|---|---|---|---|
| `BoldMigrate.Core` | `net10.0` | **Zero** dependencies | Pure domain models, enums, DTOs, interfaces, `ReportStateMachine`, `MigrationSettings`, `EventCodes`, `ErrorCatalogue`, `HostResolver`, `SqlConnectionHelper`, `LocalFolderGuard`, `UploadPathValidator`, `OutboundUrlGuard`. |
| `BoldMigrate.Workers.Protocol` | `netstandard2.0` | **Zero** dependencies | Shared IPC DTO contract (`CrystalWorkerRequest`, `CrystalWorkerEvent`, `CrystalPreflightReport`, etc.) shared across `net10.0` and `net48`. |
| `BoldMigrate.Infrastructure` | `net10.0` | `Core` | SQLite EF Core (`MigrationDbContext`, `MigrationStoreRepository`), read-only SSRS adapters, `CrystalFolderSourceAdapter`, `CrystalOleValidator`, `FileSystemStagingStore`, `InMemoryCredentialStore`. |
| `BoldMigrate.Engine` | `net10.0` | `Core`, `Infrastructure`, `Workers.Protocol` | `MigrationOrchestrator`, `CrystalConversionService`, `CrystalPreflightService`, `CrystalWorkerClient`, `CrystalExportService`, `TransformEngine`, `UploadLayer`, `RenderValidationEngine`, `DeltaSyncEngine`, `LocalFolderMigrationService`, `ExpressionTesterEngine`. |
| `BoldMigrate.Api` | `net10.0` | `Core`, `Infrastructure`, `Engine`, `Workers.Protocol` | ASP.NET Core host (`AssemblyName=BoldMigrate`), controllers, `SecurityMiddleware`, `UrlShimMiddleware`, `StagedReportServer`, `MigrationHealthChecks`, `FileLoggerProvider`, SPA in `wwwroot/`. |
| `BoldMigrate.Crystal.Engine` | `net48` | `Workers.Protocol` + `src/BoldMigrate.Crystal.Assemblies/` | CRPE/RAS STA extraction, Crystal AST formula compiler, `Pipeline`, `Ledger`, `ReportJob`, `DesignComparer`, `ImageComparer`, `AiSession`, `OpenMcdf`, `OpenTelemetry`. |
| `BoldMigrate.Workers.Crystal` | `net48` (`x64`/`x86`) | `Crystal.Engine`, `Workers.Protocol` | Dual-bitness `--worker` host (`BoldMigrate.Workers.Crystal.exe` / `BoldMigrate.Workers.Crystal.x86.exe`); packages dependencies into `Dependencies/` and child tools into `Dependencies/tools/`. |
| `BoldMigrate.Crystal.Tools/*` | `net48` / `net8.0` | `CrystalPreview` (`net48` `x64`/`x86` GAC CR), `BoldRender` (`net48` `x64`/`x86` WPF + `BoldReports.WPF.dll`), `BoldDesignerHost` (`net8.0`), `AiAssistant` (`net8.0` Anthropic SDK) | Out-of-process tools deployed under `Workers.Crystal/.../Dependencies/tools/`. |

### Key Implementation Rules

1. **Strict Read-Only Source Access:** Never add write/mutate calls to `ISourceCatalog`, `RestV2SourceAdapter`, `SoapSourceAdapter`, or `CrystalFolderSourceAdapter`.
2. **XML & XXE Safety:** Always parse `.rdl`, `.rsd`, `.rsds`, `.rds`, SOAP XML, and Crystal extraction XML using `XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit }` and `XmlResolver = null` (`System.Xml.Linq` / `XmlDocument`). Never rewrite RDL with regular expressions.
3. **State Transitions:** Always mutate `ReportRecord.State` via `ReportStateMachine.Transition(...)` (including `Discovered -> Converting -> Analysed/Blocked`, `Blocked -> Analysed`, and `Excluded` restore paths).
4. **Bold Reports JSON Escaping:** When serializing base64 `ItemContent` payloads for Bold Reports REST APIs, use `UnsafeRelaxedJsonEscaping` so `+` characters are not escaped to `\u002B`.
5. **Bold Reports SDK / CDN Parity:**
   - `BoldMigrate.Api.csproj` references Bold Reports `15.1.17` packages (`BoldReports.AspNet.Core`, `BoldReports.Net.Core`, `BoldReports.Data.*`). Keep CDN URLs in `wwwroot/index.html` and `wwwroot/preview-runner.html` aligned with the exact same `15.1.17` version (enforced in CI).
   - `BoldDesignerHost.csproj` targets `net8.0` with `BoldReports.Net.Core` `15.1.12`.
   - `BoldMigrate.Crystal.Engine` and `BoldRender` link prebuilt `net48` assemblies in `src/BoldMigrate.Crystal.Assemblies/` (`Bold.Licensing.dll`, `BoldReports.WPF.dll`, `CrystalDecisions.*`, `Newtonsoft.Json.dll`).
6. **No External Demo Server Fallback & Strict Secret Redaction:**
   - Never re-enable `DesignerMode = "online"` (`demos.boldreports.com`). Keep Phase 7 Designer snapshots strictly local (`host`, `desktop`, or `none`).
   - Pass any exception message, connection string, or external worker output through `Redactor.RedactSecrets(...)` (`CrystalSecretRedactor.RedactSecrets(...)` in `.net48`) before logging or persisting findings/artifacts.
   - Inject Crystal secrets (`BOLD_LICENSE_KEY`, `BOLD_LICENSE_OFFLINE`, `RPTTORDL_DB_LOGONS`, `ANTHROPIC_API_KEY`) solely via `CrystalWorkerEnvHelper.ApplyCredentials(ProcessStartInfo, ICredentialStore)`.
7. **Frontend Security & UX:**
   - Route all API calls through `Api.request()` in `wwwroot/js/api.js` so `X-BoldMigrate-Csrf` is attached automatically on mutating requests.
   - Escape all untrusted/server-returned strings with `escapeHtml(...)` before inserting into `innerHTML`. Keep data tables (such as dependency links and fidelity ledgers) free of interpolated `onclick` attributes (`data-*` delegation only, enforced in CI).
   - Use `withButtonProgress(...)` / `beginActivity(...)` for async actions.

---

## 4. Extending Common Areas

### Adding a Compatibility Rule
1. Add the rule entry to `data/compatibility-rules.json` (and mirror in `CompatibilityRulesLoader.GetFallbackRules()`).
2. Ensure `"article"` is a valid non-empty KB URL (`CompatibilityRulesLoader` throws on rules missing `"article"`). Set `"appliesTo": [ "Rpt" ]` for Crystal-only rules.
3. Update `TransformEngine.TransformAndClassify` if a new `FeatureTags` mapping is needed, and add unit coverage in `tests/BoldMigrate.Engine.Tests/Transform/TransformEngineTests.cs`.

### Adding an API Endpoint
1. Add the action to the appropriate controller in `src/BoldMigrate.Api/Controllers/` (`SourcesController`, `MigrationController`, `DiagnosticsController`, `SettingsController`, etc.).
2. Add the corresponding client wrapper to `src/BoldMigrate.Api/wwwroot/js/api.js` using `this.request(...)`.
3. Add integration test coverage in `tests/BoldMigrate.Api.Tests/` using `BoldMigrateApiFactory`.

### Updating SQLite Schema
`Program.cs` uses `db.Database.EnsureCreated()` paired with explicit `CREATE TABLE IF NOT EXISTS` statements (`FidelityFindings`, `ConversionArtifacts`) and idempotent `EnsureColumnsAsync(...)` (`pragma_table_info` + `ALTER TABLE`) guards across `MigrationRuns`, `CatalogItems`, `ReportRecords`, and `ValidationResults`:
- Any new table or index must include a matching `CREATE TABLE IF NOT EXISTS` / `CREATE INDEX IF NOT EXISTS` guard in `Program.cs`.
- Any new column added to an existing entity must include a matching tuple in `EnsureColumnsAsync(...)` so existing `boldmigrate.db` files upgrade cleanly without dropping data.
