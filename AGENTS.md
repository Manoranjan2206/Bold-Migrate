# AGENTS.md — Bold Reports Migrate Engineering Guidelines

This file defines the workspace architecture, build/test commands, invariants, and specialized agent skills for engineers and AI agents working on **Bold Reports Migrate**.

## 1. Repository & Solution Structure

- `BoldMigrate.slnx` — multi-targeting solution (`.NET 10`, `.NET Standard 2.0`, `.NET Framework 4.8`, and `.NET 8+` Crystal helper tools):
  - `src/BoldMigrate.Core/` (`net10.0`) — Pure domain layer (models including `FidelityFinding` and `ConversionArtifact`, enums `SourceKind`/`SourceCapabilities`/`SourceItemFormat`/`MapStatus` plus `SourceKindExtensions`, DTOs, interfaces, `ReportStateMachine`, `MigrationSettings`, `EventCodes`, `ErrorCatalogue`, `HostResolver`, `SqlConnectionHelper`, `LocalFolderGuard`, `UploadPathValidator`, `OutboundUrlGuard`, `OfficeDocumentValidator`). **Zero external dependencies.**
  - `src/BoldMigrate.Workers.Protocol/` (`netstandard2.0`) — Shared IPC contract for both worker families: Crystal (`CrystalWorkerRequest`, `CrystalWorkerEvent`, `CrystalPreflightReport`, `CrystalWorkerOptions`, `CrystalWorkerResultDto`, `CrystalWorkerFindingDto`, `CrystalWorkerArtifactDto`) and Office (`OfficeWorkerRequest`, `OfficeWorkerEvent`, `OfficeWorkerResultDto`, `OfficeWorkerFindingDto`). **Zero external dependencies.**
  - `src/BoldMigrate.Infrastructure/` (`net10.0`) — SQLite EF Core persistence (`MigrationDbContext`, `MigrationStoreRepository`), SSRS read-only adapters (`RestV2SourceAdapter`, `SoapSourceAdapter`, `SourceAdapterFactory`), Crystal local ingestion (`CrystalFolderSourceAdapter`, `CrystalOleValidator`), staging (`FileSystemStagingStore`), credential vault (`InMemoryCredentialStore`). Depends on `Core`.
  - `src/BoldMigrate.Engine/` (`net10.0`) — Business logic (`MigrationOrchestrator`, `CrystalConversionService`, `CrystalPreflightService`, `CrystalWorkerClient`, `CrystalWorkerLocator`, `CrystalWorkerEnvHelper`, `CrystalExportService`, `TransformEngine`, `CompatibilityRulesLoader`, `DependencyVerifier`, `StagedCatalog`, `UploadLayer`, `DestinationClient`, `RenderValidationEngine`, `ValidationEngine`, `DataDiffEngine`, `DeltaSyncEngine`, `LocalFolderMigrationService`, `ExpressionTesterEngine`, `MigrationLogger`, `Redactor`, `MigrationMetrics`, `EmbeddedDataSourceScanner`, `InkImageComparer`, `VisualSimilarityScorer`, the `Ai/` vision-judge namespace — `IAiVisionProvider`, `AnthropicVisionProvider`, `OpenAiCompatibleVisionProvider`, `GeminiVisionProvider`, `AiProviderFactory`, `AiVisualValidator`, `AiVerdictSchema`, `AiVerdictParser`, `AiJsonExtractor`, `AiImagePreparer`, `AiVisualPrompt`, `AiModels`, `AiOutputSchema`, and the on-demand RDL restructure `AiRdlRestructurer` / `RdlEditApplier` / `AiRestructurePrompt` — plus Office intake/conversion: `OfficeConversionService`, `OfficeWorkerClient`, `OfficeWorkerLocator`). Depends on `Core`, `Infrastructure`, and `Workers.Protocol`.
  - `src/BoldMigrate.Api/` (`net10.0`, `AssemblyName=BoldMigrate`) — ASP.NET Core host (`Program.cs`), REST controllers (`SourcesController`, `MigrationController`, `AiController`, `BoldDeleteToolController`, `DiagnosticsController`, `ScannerController`, `SettingsController`, `LocalReportViewerController`, `LocalReportDesignerController`), `SecurityMiddleware`, `UrlShimMiddleware`, local Bold Reports preview (`StagedReportServer`, `StagedReportSession`, `StagedReportRenderer`, `StagedSampleDataBuilder`, `SampleDataOptions`, `SampleValueFactory`, `SampleDataOptionsStore`), `MigrationHealthChecks`, `FileLoggerProvider`, and vanilla HTML/CSS/JS SPA in `wwwroot/`.
  - `src/BoldMigrate.Crystal.Engine/` (`net48`, `Microsoft.NETFramework.ReferenceAssemblies.net48`) — Out-of-process SAP Crystal Reports extraction (`CrystalRuntime` CRPE/RAS STA), semantic formula compiler, `Pipeline`, `Model/Ledger`, 8-phase `ReportJob`, `DesignComparer`, `ImageComparer`, `RDLConverter`, `KeyStore`, `LicenseValidator`, optional `AiSession`, and `CrystalSecretRedactor`.
  - `src/BoldMigrate.Workers.Crystal/` (`net48`, `x64`/`x86`) — Out-of-process dual-bitness worker host (`BoldMigrate.Workers.Crystal.exe` / `BoldMigrate.Workers.Crystal.x86.exe`, `--worker`, `CrystalWorkerHost`), packaging dependencies under `Dependencies/` and tools under `Dependencies/tools/`.
  - `src/BoldMigrate.Crystal.Tools/` — External tools built under worker `Dependencies/tools/`: `CrystalPreview` (`net48` `x64`/`x86`), `BoldRender` (`net48` `x64`/`x86` WPF), `BoldDesignerHost` (`net8.0`), and opt-in `AiAssistant` / `RptToRdlAi` (`net8.0`).
  - `src/BoldMigrate.Crystal.Assemblies/` — Prebuilt `net48` Crystal (`CrystalDecisions.*`) and Bold Reports (`Bold.Licensing.dll`, `BoldReports.WPF.dll`, `Newtonsoft.Json.dll`) assemblies referenced by `Crystal.Engine`, `BoldRender`, and `Workers.Ppt`.
  - `src/BoldMigrate.Workers.Office.Shared/` — Source-only folder (no `.csproj`) linked into both Office plugins: `OfficeWorkerShell` (argument/path validation, rate & verdict computation, failure frames), `OfficeWorkerContext`, `OfficeMapStatus`/`OfficeErrorCodes`, `OfficeSecretRedactor`.
  - `src/BoldMigrate.Workers.Word/` (`net10.0`, library) — Word RDL converter plugin (`BoldMigrate.Workers.Word.dll`, `WordConverterPlugin : IOfficeConverterPlugin`) loaded in-process via isolated `OfficePluginLoadContext`. Owns its `Converter/` sources and `Assemblies/` (`Syncfusion.*` `16.1200.x` / `BoldReports.WPF` `5.3460`), plus `LoggerManager` (`AsyncLocal`) and `WordFidelityInspector`.
  - `src/BoldMigrate.Workers.Ppt/` (`net10.0`, library) — PowerPoint RDL converter plugin (`BoldMigrate.Workers.Ppt.dll`, `PptConverterPlugin : IOfficeConverterPlugin`) loaded in-process via isolated `OfficePluginLoadContext`. Owns its `Converter/` sources and Syncfusion `28.2.3` .NET Core packages + `BoldReports.WPF` `5.3460`. Adds `PptFidelityInspector`.
  - `tests/` — Five xUnit test suites: `BoldMigrate.Core.Tests`, `BoldMigrate.Engine.Tests`, `BoldMigrate.Api.Tests` (`net10.0`), plus `BoldMigrate.Crystal.Engine.Tests` and `BoldMigrate.Crystal.Worker.Tests` (`net48`).
- `data/compatibility-rules.json` — Runtime compatibility rules (`CF-*` and Crystal `CR-*`) loaded by `CompatibilityRulesLoader`.
- `docs/` — Authoritative documentation (`application-spec.md`, `api-reference.md`, `deployment-and-operations.md`, `developer-guide.md`, `desktop-app-and-packaging-spec.md`, `decisions/` — ADR-001 … ADR-009).

## 2. Build, Run & Test Commands

```powershell
# Build full solution (.NET 10, netstandard2.0, net8.0 tools, x64 net48 Crystal worker/tools,
# and auto-built net10.0 Word/PowerPoint isolated plugin libraries under office-workers/)
dotnet build BoldMigrate.slnx

# Build x86 Crystal worker & tools on Windows (for 32-bit SAP CRRuntime parity)
dotnet build src/BoldMigrate.Workers.Crystal/BoldMigrate.Workers.Crystal.csproj --configuration Release -p:Platform=x86
dotnet build src/BoldMigrate.Crystal.Tools/BoldRender/BoldRender.csproj --configuration Release -p:Platform=x86
dotnet build src/BoldMigrate.Crystal.Tools/CrystalPreview/CrystalPreview.csproj --configuration Release -p:Platform=x86

dotnet test
dotnet run --project src/BoldMigrate.Api/BoldMigrate.Api.csproj --urls http://localhost:5000
```

Before concluding any code change, run `dotnet test` and confirm zero failures across all five test projects (or across the three `net10.0` test projects when running on Linux/Docker). `BoldMigrate.Crystal.Worker.Tests` also probes the `x86` Crystal worker, so build it with `-p:Platform=x86` first or that one test fails for want of the binary.

## 3. Non-Negotiable Engineering Invariants

1. **Read-Only Source Server:** `ISourceCatalog` (`RestV2SourceAdapter`, `SoapSourceAdapter`, `CrystalFolderSourceAdapter`) MUST NEVER issue write operations to SSRS/PBIRS or modify source files in place.
2. **No Plaintext Secrets in DB or Logs:** Credentials go only through `ICredentialStore` (`InMemory` or `DpapiLocal`) and are passed to Crystal workers solely via child `ProcessStartInfo.Environment` (`CrystalWorkerEnvHelper`). Always sanitize errors, connection strings, tokens, and headers with `Redactor.RedactSecrets(...)` (and `CrystalSecretRedactor` in `.net48`) before logging or exporting.
3. **XXE Prevention & No Regex on XML:** Parse `.rdl`, `.rsd`, `.rsds`, `.rds`, SOAP payloads, and Crystal extraction/data XML with `XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit }` and `XmlResolver = null` (`System.Xml.Linq` / `XmlDocument`). Never rewrite RDL with regex.
4. **State Machine Integrity:** Transition `ReportRecord.State` via `ReportStateMachine.Transition(...)`. Never bypass illegal transition checks.
5. **Bold Reports JSON Escaping, Local Snapshots & Version Parity:**
   - Serialize base64 `ItemContent` payloads with `JavaScriptEncoder.UnsafeRelaxedJsonEscaping` so `+` is preserved.
   - Keep `BoldReports.*` NuGet version (`15.1.17` in `BoldMigrate.Api.csproj`) aligned with the Bold Reports CDN script/CSS version in `wwwroot/index.html` and `wwwroot/preview-runner.html`. (Never re-enable `demos.boldreports.com` `online` fallback in `DesignerMode`.)
6. **Security Boundaries:**
   - Frontend mutating calls MUST use `Api.request()` in `wwwroot/js/api.js` so `X-BoldMigrate-Csrf` is attached (`SecurityMiddleware`).
   - Escape all server/user strings with `escapeHtml(...)` before DOM `innerHTML` insertion.
   - Preserve path-traversal guards in `FileSystemStagingStore`, `LocalFolderMigrationService`, `LocalFolderGuard`, `UploadPathValidator`, `CrystalConversionService`, `MigrationController.DownloadReportCrystalArtifact`, `LocalReportDesignerController`, and `UrlShimMiddleware.IsSafeRedirectDestination`.
7. **SQLite Schema Evolution:** `Program.cs` uses `EnsureCreated()` plus idempotent `CREATE TABLE IF NOT EXISTS` and `pragma_table_info` / `ALTER TABLE` guards (`EnsureColumnsAsync`). Any new table or column on an existing entity requires a matching startup guard in `Program.cs`.
8. **Compatibility Rules & Public Contracts:** Every rule in `data/compatibility-rules.json` MUST include a non-empty `"article"` URL. Never repurpose existing `EventCodes` or `ErrorCatalogue` codes (`CRY-*`/`CR-*` for Crystal, `AI-*` for the vision judge, `OFC-*` for Office).
9. **AI Keys, Hosts & Blast Radius (ADR-005):**
   - Vision-provider keys go to `ICredentialStore` (`AiProviderCredentialSet`) only — never SQLite, `settings.json`, a log line or a response body. The Gemini key goes in the `x-goog-api-key` **header**, never `?key=`, because a query-string secret ends up in every log on the path.
   - The Azure OpenAI endpoint is the only operator-supplied host: it MUST pass `OutboundUrlGuard.Check` at save time **and** again before every call, https required. The other three hosts stay compile-time constants.
   - AI runs **on demand only**. Nothing may call a provider during a run, and a failed AI call MUST never change a report's own validation result — there is a test asserting it.
   - AI restructure (ADR-008) edits a **candidate**, never the staged RDL: the model returns edits that `RdlEditApplier` applies with a parser and checks (queries/data sources unchanged, no unknown field, no duplicate name), connection strings are withheld from what is sent, and only an operator's Accept replaces the staged RDL, keeping the original for Revert. It never rewrites the fidelity ledger or conversion rate.
10. **Evidence Is Measured or Absent, Never Zero (ADR-006):** A metric a conversion tier did not measure is recorded as absent (`DesignImageScore = -1`), never as a passing or failing number. The default proving selection MUST keep its random control sample of clean reports, seeded from the run id — without it, "clean in pass A" is only what pass A said about itself. ADR-004's one-report-per-worker rule stands: do not make a worker outlive its report without the benchmark in ADR-006.
11. **Embedded Data Sources Bind by Name, Never by Rewrite:** A report-level connection with stored credentials is bound to a server-side data source through `dsMappings` (`{Name = <RDL DataSource Name>, DataSourceName = <server name>}`), so the uploaded RDL is byte-for-byte what was staged and the password stays in the vault and on the server. Credentials are keyed `EmbeddedDataSourceScanner.CredentialKey(reportId, dataSourceName)`. `EmbeddedDataSourceScanner.Read` returns the **raw** connection string for the upload's use — call `.Redacted()` before it reaches a response, a log or a screen. An embedded connection with no stored credentials MUST be left exactly as it was.
12. **Isolated Office Converter Plugins (No Separate Office `.exe`s):** `src/BoldMigrate.Workers.Word` and `src/BoldMigrate.Workers.Ppt` compile as `net10.0` class libraries (`OutputType=Library`, built automatically via `BoldMigrate.Api.csproj` into `office-workers/word/` and `office-workers/ppt/`) and are loaded in-process through `OfficePluginLoadContext` (`AssemblyLoadContext`) so Syncfusion `16.x`, Syncfusion `28.2.3`, and `BoldReports.AspNet.Core` `15.1.17` never share default load-context assemblies. Keep both plugins isolated in separate subdirectories and never leak their `BoldReports.WPF`/`Syncfusion` references into `BoldMigrate.Api` or `BoldMigrate.Engine`.
13. **Converted Sources Share One Path:** Branch on `SourceKind.IsConverted()` (server) / `isConvertedRun()` (SPA) for behaviour common to Crystal, Word and PowerPoint runs — fidelity ledger, reclassify, export package, no URL shim or delta sync. Reserve `IsCrystal()` / `isCrystalRun()` for Crystal-only artifacts (design/preview proof pairs, Crystal evidence, preflight).

## 4. Workspace Skills & Specialist Agents

- **Skills (`.agents/skills/`):**
  - `boldmigrate-agent-orchestration` — Master orchestration playbook for coordinating specialist agents across backend, frontend, security/QA, and docs.
  - `boldmigrate-backend-pipeline` — Extending adapters, transform rules, dependency verifier, upload policies, Playwright validation, and SQLite schema.
  - `boldmigrate-frontend-ui` — Extending the 4-step SPA, `Api.request()` CSRF client, modals, visual diff, and Bold Reports Viewer/Designer widgets.
  - `boldmigrate-security-and-diagnostics` — Security middleware, redaction, path/redirect hardening, logging, health checks, and support bundles.
  - `boldmigrate-testing-and-release` — xUnit + `WebApplicationFactory` testing, compatibility rules validation, and multi-stage Playwright Docker builds.
- **Master & Specialist Agent Profiles (`.agents/agents/`):**
  - `boldmigrate-master-orchestrator.md` — **Master Engineering Orchestrator** (plans, freezes contracts, coordinates specialists, enforces QA/security & doc gates).
  - `backend-pipeline-engineer.md` — `Core`, `Infrastructure`, `Engine`, `Api` controllers, and `compatibility-rules.json`.
  - `frontend-ui-engineer.md` — `wwwroot/` SPA, CSS design tokens, modals, and Bold Reports Viewer/Designer integration.
  - `security-and-qa-reviewer.md` — Security invariants audit and xUnit / `WebApplicationFactory` test verification.
  - `docs-and-spec-maintainer.md` — `docs/`, ADRs, `README.md`, `AGENTS.md`, and `wwwroot/workflow-guide.html`.
