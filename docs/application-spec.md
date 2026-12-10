# Bold Reports Migrate — Application & System Specification

**Status:** Implemented (Authoritative System Specification)  
**Target Runtimes:** `.NET 10` (`net10.0`) ASP.NET Core / Engine / Infrastructure / Core, `.NET Standard 2.0` (`netstandard2.0`) Worker Protocol, `.NET Framework 4.8` (`net48` `x64`/`x86`) Crystal Worker & Conversion Engine, `.NET 8+` Helper Tools, SQLite (EF Core WAL), Playwright Chromium, Bold Reports `15.1.17`

Bold Reports Migrate is a standalone enterprise migration service that converts and migrates Microsoft SQL Server Reporting Services (SSRS 2012–2022), Power BI Report Server (PBIRS), offline `.rdl` directories, SAP Crystal Reports (`.rpt`), Microsoft Word (`.docx`/`.doc`/`.docm`/`.rtf`), and PowerPoint (`.pptx`/`.ppt`/`.pptm`) estates to Bold Reports Server. It discovers and validates sources read-only, converts `.rpt` definitions out-of-process with an 8-phase proving pipeline and construct-level fidelity ledger, converts Word and PowerPoint documents in isolated `net10.0` workers, transforms and classifies `.rdl` definitions against runtime-loaded compatibility rules, validates reports locally via headless Playwright and embedded Bold Reports Viewer/Designer (plus Crystal vs. Bold visual/design evidence), executes a dependency-ordered 4-stage upload pipeline with conflict policies and dry-run planning, and supports gated production cutover with delta sync and an indexed SSRS URL compatibility shim.

---

## 1. Goals and Non-Goals

### Goals
- **Pluggable, read-only source ingestion:** Support live SSRS/PBIRS via REST API v2.0 or SOAP `ReportingService2010` (`SsrsRest`, `SsrsSoap`), offline `.rdl` directories (`LocalRdlFolder` & Local Folder Import), and SAP Crystal Reports `.rpt` files via folder discovery (`CrystalFolder`) or browser multipart upload (`CrystalUpload`) validated with OLE Compound Binary checks (`CrystalOleValidator`).
- **Out-of-process conversion & proving:** Execute SAP CRPE/RAS extraction, semantic Crystal-to-VB expression compilation (`Pipeline`), RDL 2016 generation, subreport extraction & path relinking, expression repair loops (`BoldRender`), RDL DOM confirmation, local Designer/Viewer snapshotting (`BoldDesignerHost`), and layout/preview comparison (`DesignComparer` & `ImageComparer`) in isolated `net48` child processes (`BoldMigrate.Workers.Crystal[.x86].exe`), alongside isolated `net10.0` Word and PowerPoint workers (`BoldMigrate.Workers.Word`, `BoldMigrate.Workers.Ppt`).
- **Construct-level fidelity honesty:** Record every Crystal, Word, and PowerPoint construct decision (`Mapped`, `Approximated`, `NoEquivalent`, `Unmapped`, `NotApplicable`) in `FidelityFindings`, inject configurable unmapped markers (`Visible`, `Annotation`, `None`), persist proof artifacts (`ConversionArtifacts`), and export compliance packs (`converted-rdl.zip`, `fidelity.csv`, `summary.csv`, `summary.html`, `inventory.csv`, `item-results.json`).
- **Pre-upload transformation & classification:** Strip BOMs, upgrade RDL schemas (`2008`/`2010` -> `2016`), rebind references, extract feature tags, and classify reports into `Clean`, `AutoFixed`, `NeedsReview`, `Blocked`, or `Excluded` using `data/compatibility-rules.json` (including Crystal `appliesTo: ["Rpt"]` rules).
- **Pre-upload local preview, editing & validation:** Render staged reports locally using `StagedReportServer` (`BoldReports.AspNet.Core` / `BoldReports.Net.Core` `15.1.17`) and headless Playwright Chromium (`RenderValidationEngine`), inspect Swipe/Side-by-Side/Pixel-Diff/Data-Diff/Crystal Design & Preview/Fidelity Ledger comparisons, request on-demand **Render Match (AI)** (for SSRS Viewer and Crystal preview/design renders whenever both renders are available) or multi-provider **Crystal AI Recovery**, and edit staged RDL directly in the embedded Web Report Designer.
- **Deterministic 4-stage upload & gated cutover:** Provision Categories, Data Sources, Shared Data Sets, and Reports in strict dependency order with `Skip` / `Overwrite` / `Rename` conflict policies, dry-run preview, pause/resume/retry, 5 blocking readiness gates + 1 advisory gate, delta sync, diagnostic support bundles, formatted HTML print & plain-text reports, and `UrlShimMiddleware`.
- **Standalone & Studio tools:** Provide Local Folder Import (with folder picker upload and disk folder browser), Bulk Delete (Reports, Datasets, Data Sources, Folders in Tools & Settings), Quick Compatibility Scanner (`scanner.html` + `/api/scanner/analyse` with full metadata & warnings), and Settings & Rules management. (Backend `/api/migration/expression/*` endpoints remain available via REST even with the SSRS Expression Tester hidden from the UI.)

### Non-Goals
- **Unsupported SSRS & Crystal server objects:** SSRS mobile reports (`.rsmobile`), Power BI `.pbix`, semantic models (`.smdl`), Crystal Enterprise schedules, Business Views, and custom security extensions are not migrated.
- **Non-Windows `.rpt` native extraction:** Reading binary `.rpt` files requires Windows and SAP Crystal Reports Runtime `13.0.x` (`CRY-001` on Linux/macOS); SSRS/PBIRS, `.rdl`, Word, and PowerPoint workflows run cross-platform.
- **Unsolicited cloud/demo egress:** External `demos.boldreports.com` fallback (`DesignerMode = "online"`) has been removed; RDL/XML only leaves the host to Bold Reports destination servers or when the operator explicitly initiates on-demand AI visual review / Crystal AI recovery using a configured BYOK key.
- **Multi-user concurrent sessions:** Single-operator console managing one active run at a time.

---

## 2. System Architecture

`BoldMigrate.slnx` comprises **11 source projects** (`.NET 10`, `.NET Standard 2.0`, `.NET Framework 4.8`, and `.NET 8+` helper tools), prebuilt Crystal/Bold assemblies (`src/BoldMigrate.Crystal.Assemblies/`), and **5 automated xUnit test projects**:

```mermaid
flowchart LR
    subgraph Browser["Browser SPA (wwwroot/)"]
        UI["index.html + js/*.js + css/tokens.css"]
        SCAN["scanner.html + js/scanner.js"]
        GUIDE["workflow-guide.html"]
    end

    subgraph Api["BoldMigrate.Api (ASP.NET Core, net10.0)"]
        MW["SecurityMiddleware (Headers, ApiAccessToken, CSRF)"]
        SHIM["UrlShimMiddleware (/ReportServer, /Reports/Pages/Report.aspx)"]
        CTRL["Controllers: Sources, Migration, BoldDeleteTool, Diagnostics, Scanner, Settings, LocalReportViewer, LocalReportDesigner"]
        PREV["Preview: StagedReportServer, StagedReportSession, StagedReportRenderer"]
        HC["Health Checks (/health) & FileLoggerProvider (logs/)"]
    end

    subgraph Engine["BoldMigrate.Engine (net10.0)"]
        ORCH["MigrationOrchestrator (BackgroundService)"]
        CONV["CrystalConversionService + CrystalPreflightService + CrystalWorkerClient + CrystalExportService"]
        XFRM["TransformEngine + CompatibilityRulesLoader"]
        DEP["DependencyVerifier + StagedCatalog"]
        UP["UploadLayer + DestinationClient"]
        VAL["RenderValidationEngine (Playwright) + ValidationEngine + DataDiffEngine"]
        TOOLS["DeltaSyncEngine + LocalFolderMigrationService + ExpressionTesterEngine"]
        LOG["MigrationLogger + Redactor + MigrationMetrics"]
    end

    subgraph CrystalOut["Out-of-Process Crystal Boundary (Windows)"]
        PROTO["BoldMigrate.Workers.Protocol (netstandard2.0, stdin/stdout JSON lines)"]
        WRK["BoldMigrate.Workers.Crystal (net48, x64 & x86, --worker)"]
        CENG["BoldMigrate.Crystal.Engine (net48, CRPE/RAS, Pipeline, Ledger, DesignComparer, ImageComparer)"]
        CTOOLS["Crystal.Tools: CrystalPreview (net48 x64/x86), BoldRender (net48 x64/x86), BoldDesignerHost (net8), RptToRdlAi (net8 opt-in)"]
    end

    subgraph Infra["BoldMigrate.Infrastructure (net10.0)"]
        SA["RestV2SourceAdapter / SoapSourceAdapter / CrystalFolderSourceAdapter / CrystalOleValidator"]
        DB[("SQLite + WAL (MigrationDbContext, 13 tables)")]
        STG["FileSystemStagingStore"]
        CRED["InMemoryCredentialStore (InMemory / DPAPI / AES-GCM)"]
    end

    subgraph Core["BoldMigrate.Core (net10.0)"]
        DOMAIN["Models, Enums, DTOs, Interfaces, ReportStateMachine, EventCodes, ErrorCatalogue, MigrationSettings, LocalFolderGuard, UploadPathValidator"]
    end

    UI -->|REST /api/* + X-BoldMigrate-Csrf| MW --> CTRL
    MW --> SHIM
    CTRL --> ORCH
    CTRL --> CONV
    CTRL --> PREV
    PREV -->|"preview-runner.html"| VAL
    CONV -->|stdin/stdout + child env vars| PROTO --> WRK --> CENG --> CTOOLS
    ORCH --> SA
    ORCH --> XFRM
    ORCH --> UP
    ORCH --> VAL
    UP -->|"HTTPS + Bearer JWT"| BR[("Bold Reports Server")]
    SA -->|"REST v2.0 / SOAP 2010 (Read-Only)"| SSRS[("SSRS / PBIRS")]
    Engine --> Infra --> Core
    Engine --> PROTO
    CENG --> PROTO
```

### Solution Inventory (`BoldMigrate.slnx`)

| Project / Directory | Target Framework | Responsibility |
|---|---|---|
| `src/BoldMigrate.Core/` | `net10.0` | Pure domain layer (`MigrationRun`, `CatalogItem`, `ReportRecord`, `FidelityFinding`, `ConversionArtifact`), enums (`SourceKind`, `SourceCapabilities`, `SourceItemFormat`, `MapStatus`, `ReportState`, `RunStatus`), `ReportStateMachine`, `MigrationSettings`, `EventCodes`, `ErrorCatalogue`, `HostResolver`, `SqlConnectionHelper`, `LocalFolderGuard`, `UploadPathValidator`, `OutboundUrlGuard`. Zero external dependencies. |
| `src/BoldMigrate.Infrastructure/` | `net10.0` | EF Core SQLite WAL persistence (`MigrationDbContext`, `MigrationStoreRepository`), read-only SSRS/PBIRS adapters (`RestV2SourceAdapter`, `SoapSourceAdapter`, `SourceAdapterFactory`), local `.rpt` ingestion (`CrystalFolderSourceAdapter`, `CrystalOleValidator`), staging (`FileSystemStagingStore`), credential vault (`InMemoryCredentialStore`). |
| `src/BoldMigrate.Engine/` | `net10.0` | `MigrationOrchestrator`, `CrystalConversionService`, `CrystalPreflightService`, `CrystalWorkerClient`, `CrystalWorkerLocator`, `CrystalWorkerEnvHelper`, `CrystalExportService`, `OfficeConversionService`, `OfficeWorkerClient`, `OfficeWorkerLocator`, `TransformEngine`, `CompatibilityRulesLoader`, `DependencyVerifier`, `StagedCatalog`, `UploadLayer`, `DestinationClient`, `RenderValidationEngine`, `ValidationEngine`, `DataDiffEngine`, `DeltaSyncEngine`, `LocalFolderMigrationService`, `ExpressionTesterEngine`, `MigrationLogger`, `Redactor`, `MigrationMetrics`, `Transform/EmbeddedDataSourceScanner`, `Validation/InkImageComparer`, `Validation/VisualSimilarityScorer`, and the `Ai/` namespace (`IAiVisionProvider`, `AnthropicVisionProvider`, `OpenAiCompatibleVisionProvider`, `GeminiVisionProvider`, `AiProviderFactory`, `AiVisualValidator`, `AiVerdictSchema`, `AiVerdictParser`, `AiJsonExtractor`, `AiImagePreparer`, `AiVisualPrompt`, `AiModels`, `LocalClaudeKeyLocator`, `AiRdlRestructurer`, `RdlEditApplier`, `AiPrivacyMasker`, `RdlSkeletonExtractor`, `IRdlVerificationGate`). |
| `src/BoldMigrate.Api/` | `net10.0` | ASP.NET Core host (`AssemblyName=BoldMigrate`, `Program.cs`), REST controllers (`SourcesController`, `MigrationController`, `BoldDeleteToolController`, `DiagnosticsController`, `ScannerController`, `SettingsController`, `LocalReportViewerController`, `LocalReportDesignerController`, `AiController`, `SupportController`), `SecurityMiddleware`, `UrlShimMiddleware`, local Bold Reports `15.1.17` preview server (`StagedSampleDataBuilder`, `SampleDataOptions`, `SampleValueFactory`, `SampleDataOptionsStore`, `StagedReportRenderer`, `BoldRdlVerificationGate`), `MigrationHealthChecks`, `FileLoggerProvider`, and SPA assets in `wwwroot/`. Auto-copies built Crystal workers into `crystal-worker/` (`CopyCrystalWorkerIfBuilt`) and Word/PowerPoint workers into isolated `office-workers/word/` and `office-workers/ppt/` (`CopyOfficeWorkersIfBuilt`). |
| `src/BoldMigrate.Workers.Protocol/` | `netstandard2.0` | Shared IPC DTOs for both worker families — Crystal (`CrystalWorkerRequest` `Protocol=1`, `CrystalWorkerEvent`, `CrystalWorkerOptions`, `CrystalPreflightReport`, `CrystalPreflightProbe`, `CrystalWorkerResultDto`, `CrystalWorkerFindingDto`, `CrystalWorkerArtifactDto`) and Office (`OfficeWorkerRequest` `Protocol=1`, `OfficeWorkerEvent`, `OfficeWorkerResultDto`, `OfficeWorkerFindingDto`). Zero dependencies. |
| `src/BoldMigrate.Crystal.Engine/` | `net48` | Core `.rpt` extraction & conversion engine (`CrystalReportToSSRSConverterEngine`, `CrystalRuntime` CRPE/RAS STA, Crystal formula lexer/parser/VB emitter, `Pipeline`, `Model/Ledger`, `Modules/ReportJob` 8-phase driver, `Modules/Compare/DesignComparer`, `Modules/Compare/ImageComparer`, `Modules/RDLConverter`, `Modules/KeyStore`, `Modules/LicenseValidator`, `Modules/Ai/AiSession`, `CrystalSecretRedactor`). References `OpenMcdf` `3.3.0`, `OpenTelemetry` `1.15.3`, and prebuilt DLLs in `src/BoldMigrate.Crystal.Assemblies/`. |
| `src/BoldMigrate.Workers.Crystal/` | `net48` (`x64`/`x86`) | Out-of-process worker (`--worker`, `CrystalWorkerHost.cs`), outputting `BoldMigrate.Workers.Crystal.exe` (`x64`) and `BoldMigrate.Workers.Crystal.x86.exe` (`x86`) with `App.config`/`App.x86.config` (`useLegacyV2RuntimeActivationPolicy="true"`, `legacyCorruptedStateExceptionsPolicy`) and `Dependencies/studio.settings.ini`. |
| `src/BoldMigrate.Crystal.Tools/CrystalPreview/` | `net48` (`x64`/`x86`) | Uses GAC SAP Crystal assemblies to export `.rpt` preview PDFs/PNGs (`CrystalPreview.exe`). |
| `src/BoldMigrate.Crystal.Tools/BoldRender/` | `net48` (`x64`/`x86`) | WPF + Syncfusion `20.2.0.36` + `BoldReports.WPF.dll` tool that validates RDL expressions and renders Bold preview PDFs/PNGs (`BoldRender.exe`). |
| `src/BoldMigrate.Crystal.Tools/BoldDesignerHost/` | `net8.0` | Headless Edge/Chrome local Bold Reports `15.1.12` Designer & Viewer snapshot host (`BoldDesignerHost.exe`). |
| `src/BoldMigrate.Crystal.Tools/AiAssistant/` | `net8.0` | Optional Anthropic SDK `13.3.0` repair CLI (`RptToRdlAi.exe`), active only when `Conversion.AiEnabled = true`. |
| `src/BoldMigrate.Workers.Office.Shared/` | source-only | Shared Office plugin shell linked into both Office plugins (`OfficeWorkerShell`, `OfficeWorkerContext`, `OfficeMapStatus`/`OfficeErrorCodes`, `OfficeSecretRedactor`). No `.csproj`. |
| `BoldMigrate.Workers.Word` | `net10.0` | Isolated Word plugin library (`BoldMigrate.Workers.Word.dll`, `WordConverterPlugin : IOfficeConverterPlugin`). Owns migrated `Converter/RDLHelper.cs`, `WordToRdlConverter.cs`, and prebuilt `Assemblies/` (`Syncfusion.*` `16.1200.x` / `BoldReports.WPF` `5.3460`), plus `SkiaSharp` `2.88.8`. Adds `LoggerManager` (`AsyncLocal`) and `WordFidelityInspector`. |
| `BoldMigrate.Workers.Ppt` | `net10.0` | Isolated PowerPoint plugin library (`BoldMigrate.Workers.Ppt.dll`, `PptConverterPlugin : IOfficeConverterPlugin`). Owns migrated `Converter/{PresentationToRdlConverter,RDLHelper,RectangleF}.cs`; references Syncfusion `28.2.3` `.NET Core` packages, `BitMiracle.LibTiff.NET` `2.4.649`, `SkiaSharp.NativeAssets.Linux`, `HarfBuzzSharp.NativeAssets.Linux`, and `BoldReports.WPF.dll`. Adds `PptFidelityInspector`. |
| `tests/` (5 suites) | `net10.0` & `net48` | `BoldMigrate.Core.Tests`, `BoldMigrate.Engine.Tests`, `BoldMigrate.Api.Tests` (`net10.0`), plus `BoldMigrate.Crystal.Engine.Tests` and `BoldMigrate.Crystal.Worker.Tests` (`net48`). |

---

## 3. Source Abstractions (`SourceKind`, `SourceCapabilities`, `SourceItemFormat`)

`GET /api/sources` returns descriptors built from `BoldMigrate.Core.Enums.SourceKind` and `[Flags] SourceCapabilities`:

| `SourceKind` | Capabilities Flags | Format (`SourceItemFormat`) | Notes |
|---|---|---|---|
| `SsrsRest` (`0`) | `CanListFolders \| CanReadParameters \| CanReadPolicies \| CanListSubscriptions \| CanRenderSource \| CanReportModifiedUtc` (`63`) | `Rdl`, `Rds`, `Rsds`, `Rsd`, `Resource` | SSRS 2017+ & PBIRS REST API v2.0 read-only adapter (`RestV2SourceAdapter`). |
| `SsrsSoap` (`1`) | Same `63` flags | `Rdl`, `Rds`, `Rsds`, `Rsd`, `Resource` | SSRS 2012–2016 `ReportService2010` SOAP fallback (`SoapSourceAdapter`). |
| `LocalRdlFolder` (`2`) | `CanListFolders \| CanReportModifiedUtc` (`33`) | `Rdl`, `Rds`, `Rsds`, `Rsd` | Local folder ingestion. |
| `CrystalFolder` (`3`) | `CanListFolders \| CanReportModifiedUtc` (`33`) | `Rpt` | Local directory scan via `CrystalFolderSourceAdapter` (validates path via `LocalFolderGuard` and `.rpt` header via `CrystalOleValidator`). |
| `CrystalUpload` (`4`) | `None` (`0`) | `Rpt` | Direct browser `.rpt` upload (`POST .../crystal/upload`), max 50 MB per file / 200 MB per batch. |
| `PowerPointUpload` (`5`) | `None` (`0`) | `Pptx` (`7`) | Direct browser `.pptx` / `.ppt` / `.pptm` upload (`POST .../office/upload?sourceKind=PowerPointUpload`), max 100 MB per file / 400 MB per batch. Converted in-process by `BoldMigrate.Workers.Ppt.dll` inside `OfficePluginLoadContext`. |
| `WordUpload` (`6`) | `None` (`0`) | `Docx` (`8`) | Direct browser `.docx` / `.doc` / `.docm` / `.rtf` upload (`POST .../office/upload?sourceKind=WordUpload`), same size limits. Converted in-process by `BoldMigrate.Workers.Word.dll` inside `OfficePluginLoadContext`. |

`SourceKindExtensions` groups these: `IsCrystal()` covers `CrystalFolder`/`CrystalUpload`, `IsOffice()` covers `WordUpload`/`PowerPointUpload`, and `IsConverted()` is their union — the predicate used wherever behaviour belongs to any converter-produced run (fidelity ledger, reclassify, export package, no URL shim or delta sync).

`OfficeDocumentValidator.LooksLikeOfficeDocument(...)` checks the container before any Office upload is staged: the ZIP signature plus `[Content_Types].xml` and a `word/` or `ppt/` part for OOXML, the CFBF signature for `.doc`/`.ppt`, and the RTF header for `.rtf`. Mismatched or renamed files are rejected with `OFC-001` at intake.

`CrystalOleValidator.IsValidRptStream(...)` validates the 8-byte OLE Compound File Binary (`CFBF`) signature (`D0 CF 11 E0 A1 B1 1A E1`) before accepting any `.rpt`; invalid files are flagged with `SRC-010` and skipped before worker invocation.

---

## 4. Crystal Reports Preflight & 8-Phase Proving Pipeline

### Preflight (`CrystalPreflightService` & `SourcesController`)
`GET|POST /api/sources/preflight` verifies host readiness and returns `CrystalPreflightReport` (`ready`, `isWindows`, `crystalRuntimeInstalled`, `crystalRuntimeBitness`, `crpe32Loadable`, `boldLicenseConfigured`, `boldLicenseSource`, `boldLicenseValid`, `localDbInstalled`, `browserInstalled`, `browserPath`, `workerAvailable`, `designerHostAvailable`, `aiAssistantAvailable`, `aiKeyConfigured`, `probes[]`):
- **Non-Windows (`CRY-001`):** Returns `ready: false`, `isWindows: false`.
- **Worker availability (`CRY-003`):** Uses `CrystalWorkerLocator` (`BOLDMIGRATE_CRYSTAL_WORKER_DIR`, `<AppBase>/crystal-worker`, `<AppBase>`, or repository `bin/` directories, probing `Debug` before `Release` in `Debug` builds and resolving `x64`/`x86` independently so an `x86`-only directory does not shadow `x64`).
- **Dynamic bitness matching:** Probes with `BoldMigrate.Workers.Crystal.exe` (`x64`) and, if GAC detects `x86` Crystal Runtime, automatically re-probes with `BoldMigrate.Workers.Crystal.x86.exe`.
- **CRPE native engine (`CRY-002`, `CRY-004`):** Verifies `CrystalDecisions.CrystalReports.Engine` in the `.NET Framework` GAC and tests `LoadLibrary` on `crpe32.dll` inside an STA thread (scoping `SetDllDirectory` around `LoadLibrary` so native sibling DLLs resolve cleanly).
- **License (`LIC-001`):** Checks `ICredentialStore` (`vault`), then `BOLD_LICENSE_KEY` (`environment`), respecting `IsOfflineKey` / `BOLD_LICENSE_OFFLINE` (remedy directs UI operators to Step 1 **Crystal Setup & DB Logons** or `BOLD_LICENSE_KEY`, with `.env` beside the worker as an optional CLI fallback).
- **Optional tooling probes:** LocalDB (`RptToRdlPreview`), headless Edge/Chrome, `BoldDesignerHost.exe`, and `RptToRdlAi.exe` / multi-provider AI key state.

### Out-of-Process 8-Phase Conversion (`CrystalConversionService` & `ReportJob`)
When `POST /api/migration/runs/{id}/crystal/convert` starts, `CrystalConversionService` sets `RunStatus.Converting`, copies secrets strictly via `ProcessStartInfo.Environment` (`CrystalWorkerEnvHelper`, forwarding `BOLD_LICENSE_KEY`, `RPTTORDL_DB_LOGONS`, and `AI_PROVIDER`/`AI_MODEL`/`AI_API_KEY`/`AI_ENDPOINT`/`AI_DEPLOYMENT` + `ANTHROPIC_API_KEY`), and runs reports concurrently up to `ResolveParallelism(...)` (`0` = auto-resolved from CPU, available memory at `Conversion.PerReportBudgetMb`, and evidence tier; explicit `1..16`). Both `CrystalWorkerHost` and `OfficeWorkerShell` force UTF-8 `Console.InputEncoding` and strip leading `\uFEFF` BOMs from stdin JSON. Each report streams `CrystalWorkerEvent` lines through phases 1–8:

| Phase | Action & Outputs |
|---|---|
| **1. Crystal Design & Extract** | Captures `1-crystal-design.png` and extracts properties, sections, objects, formulas, SQL/tables, parameters, and subreports via `CrystalRuntime` STA into `3-extraction/<name>.report.xml`. |
| **2. Crystal Preview Snapshot** | Invokes `CrystalPreview.exe` using live DB logons (`RPTTORDL_DB_LOGONS`), CSV folders seeded into LocalDB `RptToRdlPreview`, or saved `.rpt` data to produce `2-crystal-preview.pdf` and `2-crystal-preview-p*.png`. |
| **3. Extraction Summary** | Summarizes extracted structure and registers every leaf property/expression into `Model.Ledger` initialized as `Unmapped`. |
| **4. Map to RDL (`Pipeline`)** | Compiles Crystal formulas (`CrystalFormulaTokenizer` -> `CrystalFormulaParser` -> `VbExpressionEmitter`), maps bands/Tablix/CrossTab/charts/subreports to RDL `2016/01`, emits `4-rdl/<name>.rdl` + per-subreport `.rdl` files, rewrites subreport paths via `XDocument`, injects markers per `Conversion.MarkerStyle` (`Visible`, `Annotation`, `None`), and writes `*.mapping.csv` / `*.mapping-summary.txt`. |
| **5. Expression Check & Repair** | Runs `ExpressionValidator` + `BoldRender.exe` repair loop (up to `Conversion.ExpressionLoops`, writing `5-expressions.csv`). |
| **6. RDL Schema Confirmation** | Validates RDL against Bold Reports `BoldReports.RDL.DOM.ReportDefinition` and XML schema checks (`RdlChecks.Check`). |
| **7. Bold Designer & Preview** | Captures local-only snapshots via `BoldDesignerHost.exe` (`7-bold-designer.png`, `7-bold-viewer.png`) or desktop Designer, renders `7-bold-preview.pdf` / `7-bold-preview-p*.png` via `BoldRender.exe`, plus `7-rdl-design.png`. (`online` `demos.boldreports.com` fallback is permanently disabled.) |
| **8. Design & Preview Compare** | `DesignComparer` checks bands/items/fonts/colors/borders/positions and documents ledger approximations (`8-design-checks.csv`). `ImageComparer` compares ink pixels with configurable radius dilation (`Conversion.PreviewRadius`) and strip alignment (`8-design-diff.png`, `8-preview-diff-p*.png`). Produces verdicts `CONVERTED 100%`, `ACCEPTED`, `NEEDS REVIEW`, or `FAILED` against `Conversion.AcceptRate` (`95%`) and `Conversion.DesignTarget` (`98%`). |

If `Conversion.AiEnabled = true` (or when triggered on demand via `POST /api/migration/runs/{id}/crystal/ai-recover`), Phases 4–8 can be re-evaluated iteratively via `RptToRdlAi.exe` across any configured provider (`Anthropic`, `OpenAI`, `Google Gemini`, `Azure OpenAI`) on extraction XML without re-reading `.rpt` or sending Designer PNGs, stopping on `Conversion.AiStall` non-improving attempts or `Conversion.AiBudgetSeconds` and rolling back regressions.

Upon completion, `CrystalConversionService` stages `.rdl` outputs into staging (keeping `.rpt` copies in `__sources/`), populates `FidelityFindings` & `ConversionArtifacts`, computes `ReportRecord` rates (`ConversionRate`, `MappingRate`, `ExpressionRate`, `DesignRate`, `PreviewRate`), and runs `TransformEngine` (`data/compatibility-rules.json` including `CR-*` rules) so reports transition cleanly into `Analysed` or `Blocked`.

---

## 4a. Word & PowerPoint Conversion (`OfficeConversionService` & the Office Workers)

Office documents reach Step 2 through the same catalog, ledger and state machine as every other source, but through a much shorter pipeline than Crystal's eight phases (see ADR-007).

### Intake (`POST .../office/upload?sourceKind=`)
`OfficeConversionService.StageUploadedFilesAsync(...)` validates each uploaded file in order — `UploadPathValidator.TryResolve` (traversal and extension), the 100 MB per-document ceiling, then `OfficeDocumentValidator` — and stages survivors under the run's `__sources/` subtree. Each accepted document becomes one `CatalogItem` (`SourceFormat` `Docx` or `Pptx`, SHA-256 `SourceContentHash`) plus one `ReportRecord` (`Discovered`, idempotency key from `UploadLayer.ComputeIdempotencyKey`). Rejected files come back in `rejectedFiles` with a reason; nothing partially-valid is staged.

### Conversion (`POST .../office/convert`)
`ConvertOfficeRunAsync(...)` sets `RunStatus.Converting` and converts up to `Conversion.MaxParallel` documents concurrently (`0` = auto `Math.Clamp(ProcessorCount / 2, 2..8)`, explicit `1..16`), bounded by `Conversion.TimeoutSeconds`. For each document it:

1. Transitions the record to `Converting` via `ReportStateMachine`.
2. Invokes `BoldMigrate.Workers.Word.dll` or `BoldMigrate.Workers.Ppt.dll` inside an isolated `OfficePluginLoadContext` (`AssemblyLoadContext`) via `OfficeWorkerLocator` and `OfficeWorkerClient`, passing an `OfficeWorkerRequest` naming a per-document output root under `office-out/<catalogItemId>`.
3. Streams `OfficeWorkerEvent` frames (`phase`, `log`, `finding`, `result`, `error`), redacting every message with `Redactor.RedactSecrets(...)`.
4. Persists the worker's findings as `FidelityFinding` rows and rolls them up onto the record (`FidelityMapped`/`Approximated`/`NoEquivalent`/`Unmapped`/`NotApplicable`, `ConversionVerdict`, `ConversionRate`, `MappingRate`).
5. Stages the produced RDL (original under `StageOriginalAsync`, rewritten under `StageFileAsync`) after running it through `TransformEngine.TransformAndClassify`.
6. Assigns the bucket and state: `Blocked` when no RDL was produced or the worker reported `Blocked`/`Failed`; `NeedsReview` on any `NoEquivalent`/`Unmapped` finding or a `NEEDS REVIEW` verdict; `AutoFixed` when only approximations remain; otherwise `Clean`. The run ends at `RunStatus.Analysed`, `CurrentStep = 2`.

### Fidelity Inspection
Each worker walks its own document model before conversion so Step 2 has something concrete to triage:

| Worker | Walks | `Mapped` | `Approximated` | `NoEquivalent` | `NotApplicable` |
|---|---|---|---|---|---|
| `BoldMigrate.Workers.Word.dll` (`WordFidelityInspector`) | `WordDocument.Sections`, `HeadersFooters`, `ICompositeEntity.ChildEntities` | Table, Picture, TextBox, Hyperlink | AutoShape, Shape, GroupShape, Chart, Field | Form fields, `OleObject`, Footnote, `WMath` | Comment, `BookmarkStart` |
| `BoldMigrate.Workers.Ppt.dll` (`PptFidelityInspector`) | `IPresentation.Slides`, `IShapes` (recursing into `IGroupShape`) | Slide, Picture, Table, TextBox | AutoShape, Chart, SmartArt | Animation / Transition (only when `SlideTransition.TransitionEffect != None`), embedded media | Slide notes |

### Error Codes
| Code | Raised when |
|---|---|
| `OFC-001` | The uploaded bytes are not a readable document of the claimed type (renamed, corrupt, or password-protected), or the staged source has gone missing. |
| `OFC-002` | The converter finished but produced no RDL definition. |
| `OFC-003` | The converter plugin faulted or timed out. |
| `OFC-004` | No `BoldMigrate.Workers.Word.dll` / `BoldMigrate.Workers.Ppt.dll` was found (set `BOLDMIGRATE_OFFICE_WORKER_DIR` or deploy them to `<AppBase>/office-workers`). |

Office runs have no renderable source: `RenderValidationEngine` returns early for `IsOffice()` runs, `GET .../screenshots/{reportId}/source.png` early-outs, and the Compare modal opens on the **Fidelity** tab with the Crystal-only design/preview/evidence tabs hidden.

---

## 5. End-to-End Bold Reports Tool Studio SPA (`wwwroot/`)

The SPA (`src/BoldMigrate.Api/wwwroot/index.html`) implements the **6-screen Bold Reports Tool Studio** design system (`tokens.css` + `theme.css` supporting Light and Dark mode via `bm-theme`, local `/img/bold-reports-logo-color.svg`) behind a persistent `64px` top bar featuring the `Migrate` pill, `All Tools ▾` mega-dropdown, active run status pill, direct `Settings & AI Keys` / `Compatibility Rules` / `Workflow Guide` links, Light/Dark toggle, `Tools & Settings`, and `+ New Run`.

### Screen 1 — Tool Hub Home (`app.js`)
- Hero flow badge (`RPT / DOCX / PPTX / SSRS → RDL 2016 → Bold Reports`), instant search (`#tool-hub-search`), 4 category filter pills (`All Workflows`, `Convert to RDL`, `Migrate RDL / SSRS`, `Pre-Check Scanner`), and a balanced **6-card (3×2) directory**:
  1. `Crystal Reports (.rpt) to RDL` (`crystal`)
  2. `Word (.docx / .rtf) to RDL` (`word`)
  3. `PowerPoint (.pptx) to RDL` (`powerpoint`)
  4. `SSRS / PBIRS Server Migration` (`live`)
  5. `Local .RDL Folder Importer` (`folder`)
  6. `Quick .RDL Compatibility Scanner` (`scanner`)
- Operational utilities (`Data Sources & Bulk Remap`, `Bold Reports Bulk Delete`) and configuration (`Settings & AI Vision Keys`, `Compatibility Rules`, `Diagnostics & Health`) live inside the persistent `Tools & Settings` studio and `All Tools ▾` mega-dropdown so the Home launcher remains clean and symmetric; `SSRS Expression Tester` and standalone `Staged Viewer & Designer` launcher cards are removed/hidden.
- Shows a Resume Active Run banner whenever an active run has progress.

### Screen 2 — Step 1: Focused Source Intake (`connections.js`, `office.js`, `tools.js`)
- Sub-header breadcrumb (`All Tools / ...`), inline 3-step stepper (`1. Connect`, `2. Assess & Verify`, `3. Publish`), `Switch Source ▾` menu, slim 1-row pipeline overview strip, collapsible Target Bold Reports Server accordion (optional during conversion/assessment, required before publishing), and collapsible worker output logs:
  1. **Live SSRS Server (`SsrsRest` / `SsrsSoap`):** Read-only source test/connect (`Integrated`, `WindowsExplicit`, HTTPS `Basic`), Bold Reports destination auth (`/token` or Bearer JWT), `POST .../fetch`, `POST .../check`, plus contextual **Data Sources & Embedded Connections** slide-over drawer (`validate-and-save`, TLS `TrustServerCertificate`, `bulk-remap`, `InMemory` vs `DpapiLocal` credential storage, and `dsMappings` vault binding for embedded connections).
  2. **Unified Local .RDL Folder (`LocalRdlFolder`):** Supports browser folder selection & upload (`POST .../local-folder/upload` via `Select Folder` / drag-and-drop) as well as disk folder scanning (`POST .../local-folder/discover`, disk folder browser `GET .../local-folder/browse`, or `POST .../fetch`), auto-detects sibling `Datasources` (`.rsds`/`.rds`) and `Datasets` (`.rsd`) via `LocalFolderGuard` / `UploadPathValidator`, and stages reports straight into Step 2 for preview, diff, and dependency rebinding.
  3. **Crystal Reports (.rpt) (`CrystalUpload` / `CrystalFolder`):** Switch between **Upload Files** (`POST .../crystal/upload`) and **Folder Path** (`POST .../crystal/discover-folder`), Runtime/License & Evidence Tier (`Full` | `Essential` | `None`) bar with `#drawer-crystal-setup` slide-over (`GET .../sources/preflight`, write-only `POST .../crystal/credentials`, structured/JSON DB logons, `BOLD_LICENSE_KEY`, CSV folders, `DesignerMode`, `MarkerStyle`, `KeepEvidence`, and opt-in AI repair), plus `POST .../crystal/convert`. `Prove Selected` re-runs chosen reports at `full` (`GET .../crystal/proof-selection` defaults to flagged reports plus a 5% control sample of clean reports).
  4. **PowerPoint (`PowerPointUpload`) & Word (`WordUpload`):** Dropzone + file/folder pickers (`office.js`) queueing `.pptx`/`.ppt`/`.pptm` or `.docx`/`.doc`/`.docm`/`.rtf` (client-side lock-file skip), conversion fidelity & `ConversionTimeoutSeconds` notice, then `POST .../office/upload?sourceKind=` and `POST .../office/convert`.

### Screen 3 — Step 2: Assess & Verify (`library.js`, `validation.js`)
- Opens on a **6-card KPI overview row** derived from the single fetched report list: *All Items*, *Ready / Auto-Fix*, *Needs Review*, *Blocked*, *Visually Verified* (all 5 interactive filter buttons), and *Avg. conversion* (converted runs; shown as `—` when no rate was measured per ADR-006) or *Folders* (RDL sources).
- Top actions include the **Data Sources & Embedded** slide-over drawer trigger, `Verify Links` (`GET .../dependencies/verify` + inline `POST .../rebind-reference`), `↻ Re-assess` (including `reclassify` on converted runs), `Prove Selected` (Crystal), `Export Pack ▾` (`converted-rdl.zip`, `fidelity.csv`, `summary.html`), and `Validate Visuals (Playwright)`.
- Includes Construct Fidelity rollup card (`isConvertedRun()`), multi-provider **Crystal AI Recovery** card (`GET/POST .../crystal/ai-recover` for failed/missed Crystal reports), opt-in **AI Auto-Fix & Verify** card (`GET/POST .../ai-auto-fix` across all source kinds with a 3-attempt verified loop + **1-click Support Escalation Confirmation Banner**), `Table` / `Cards` segmented toggle, and sticky bulk action bar (`Skip Visual Check & Publish →`, `Continue to Publish & Cutover (N) →`).
- Runs headless **Playwright Chromium** validation (`POST .../validate-render?concurrency=5`, skipping `Blocked` & `Excluded` cleanly) against `preview-runner.html` (`StagedReportServer` `15.1.17` + `StagedReportRenderer`), or opens staged reports in the embedded **Viewer** (with `Live / Staged DB` vs `Sample Data (No DB)` + JSON/CSV export) and **Web Report Designer (`15.1.17`)** with its lightweight **AI Copilot** drawer.

### Screen 4 — Compare, AI Judge & Inspection (`modals.js`)
- Header with `← Back to Assess`, similarity/verdict & fidelity pills, `Open Viewer`, `Open in Designer`, `⚑ Flag`, `✓ Approve Report`, `Reference PNG` upload, and `↻ Source Snapshot`.
- Grouped inspection tabs (`Fit` / `100%` zoom bar on visual modes):
  - **Visual:** `Swipe Slider`, `Side-by-Side`, `Pixel Diff` (plus Crystal image-pair selector and `InkImageComparer` diff served at `visual-diff.png`).
  - **AI & Fix:** `Render Match (AI)` (available for SSRS Viewer renders and Crystal preview/design renders whenever both source/Crystal and Bold Reports renders are captured via `GET/POST .../ai-visual-verdict?pairId=`, plus Zero-PII single-image sample layout audit via `POST .../ai-layout-audit`), `Fix & Layout (AI)` (unified AI auto-fix, reversible masking, parameter input prompts, gated SQL Query & Fields diff approval, 3-attempt verification trace, `.original.rdl` revert, and 1-click Support escalation), and `Crystal AI Recovery` (Crystal runs only via `GET/POST .../crystal/ai-recover`).
  - **Inspection:** `Fidelity Ledger` (converted runs), `RDL XML Diff` (`GET .../rdl`), `Data Diff` (SSRS/RDL via `GET .../data-diff`), plus Crystal `Design Proof`, `Preview Pages`, and `Evidence`.

### Screen 5 — Step 3: Publish, Cutover & Compliance Pack (`migration.js`, `DiagnosticsController`)
- 7/5 Studio grid:
  - **Left Column:** Segmented Conflict Policy pills (`Skip Existing`, `Overwrite`, `Rename (_migrated)`), `Verify Dependencies`, `Run Dry-Run` (`POST .../upload/dry-run`), 4-stage upload (`Folders -> Data Sources -> Shared Datasets -> Reports`), Pause/Resume, Retry Failed, and collapsible live execution log + uploaded server items + `GET .../upload/outcome` breakdown.
  - **Right Column:** Cutover Readiness Gates (5 blocking gates + advisory `/ReportServer` SSRS URL Compatibility Shim toggle on non-converted runs, incremental SHA-256 `Delta Sync` on SSRS/RDL runs, `Finalize Cutover →`) and **Converted Output & Compliance Pack** (`converted-rdl.zip`, `summary.html`, `fidelity.csv`, formatted HTML Print Report via `/api/diagnostics/runs/{id}/report-pdf?format=html` or `/report-summary`, plain-text `migration-report-{id}.txt`, and redacted `Support Bundle (.zip)`).

### Screen 6 — Utilities & Settings Studio (`268px` Rail, `tools.js`, `ai.js`, `bolddelete.js`)
- Left navigation rail (`268px`) exposing **4 Tools & Utilities** (`Quick .RDL Scanner` with optional Deep Server Analysis via `/api/scanner/analyse` + `/scanner.html`, `Local .RDL Folder` DataSource/Dataset subfolder overrides + Browse, `Data Sources & Bulk Remap`, `Bold Reports Bulk Delete`) and **5 Settings & AI Key Views** (`Engine & Upload Tuning`, `Crystal & Document Conversion Defaults` clarifying `ConversionTimeoutSeconds` governs both Crystal and Office workers, `AI Review Providers (BYOK)` with 4 clickable provider cards & `Test Key`, `Compatibility Rules (18)` via `/api/settings/rules`, and `Diagnostics & Health` via `/health`).

---

## 6. State Models

### `RunStatus`
`Draft` -> `Connected` -> `Discovered` -> (`Converting` for `.rpt` sources ->) `Analysed` -> (`Validating` <-> `Validated`) -> `Uploading` -> `Uploaded` -> `CutOver` (or `Abandoned` from any active state).  
On process startup, `MigrationOrchestrator.ExecuteAsync` recovers active runs interrupted in transient `Converting` (resets run and `ReportState.Converting` records to `Discovered`), `Uploading` (resets run to `Validated` and `Uploading` records to `UploadFailed`), or `Validating` (resets run to `Analysed`), logging `RUN-RESUME` and rehydrating `_settings.DestinationServerUrl`.

### `ReportState` (`ReportStateMachine`)
Legal transitions enforced by `BoldMigrate.Core.StateMachine.ReportStateMachine`:

```mermaid
stateDiagram-v2
    [*] --> Discovered
    Discovered --> Staged
    Staged --> Analysed
    Discovered --> Analysed
    Discovered --> Converting
    Converting --> Analysed
    Converting --> Blocked
    Converting --> Discovered
    Analysed --> Converting
    Analysed --> Analysed
    Blocked --> Analysed
    Analysed --> Blocked
    Analysed --> Queued
    Analysed --> Validating
    Queued --> Validating
    Queued --> Uploading
    Validating --> AutoPassed
    Validating --> AwaitingReview
    Validating --> ValidationFailed
    ValidationFailed --> Validating
    ValidationFailed --> AwaitingReview
    AwaitingReview --> Approved
    AwaitingReview --> Flagged
    AwaitingReview --> Validating
    Flagged --> Validating
    Flagged --> AwaitingReview
    AutoPassed --> Approved
    AutoPassed --> Queued
    AutoPassed --> Uploading
    AutoPassed --> Validating
    Approved --> Queued
    Approved --> Uploading
    Approved --> Validating
    Uploading --> Uploaded
    Uploading --> UploadFailed
    UploadFailed --> Queued
    UploadFailed --> Uploading
    Uploaded --> Validating
    Uploaded --> Uploading
```

*(In addition: any state other than `Excluded` may transition to `Excluded` with an optional `ExcludedReason`; `Excluded` can be re-selected back into `Analysed`, `Queued`, `AutoPassed`, `Approved`, `AwaitingReview`, `ValidationFailed`, `Flagged`, `Uploaded`, or `UploadFailed`; and re-assessing/deleting destination items resets validated or uploaded states back to `Analysed`.)*

---

## 7. Transform, Compatibility & Persistence Model

### RDL Rewrite Actions (`TransformEngine`)
All XML processing uses `System.Xml.Linq` and `XmlReader` with `DtdProcessing.Prohibit` and `XmlResolver = null` (never regex):
- `TR-STRIP-BOM`: Strips leading UTF-8 BOM (`0xEF 0xBB 0xBF`).
- `TR-REBIND-DS`: Rebinds `DataSourceReference` using discovered data source map.
- `TR-MAP-DSET`: Maps `DataSetReference` using discovered dataset map.
- `TR-PATH-SUB`: Strips leading `/` on `Subreport/ReportName` paths.
- `TR-PATH-DRILL`: Strips leading `/` on `Drillthrough/ReportName` paths.
- `TR-SCHEMA-UP`: Upgrades RDL `2008/01` or `2010/01` namespaces to `2016/01/reportdefinition`.

### Compatibility Rules (`data/compatibility-rules.json`)
Loaded and cached by `CompatibilityRulesLoader` (`Transform.RulesRefreshHours`). Every rule **must** specify a non-empty `article` URL. Bundled rules (`version: "2026.11.1"`, **18 rules**):
- **SSRS / RDL rules (`13`):**
  - `NeedsReview`: `CF-ASSEMBLY` (`CodeModule`), `CF-UNSUPPORTED-TYPE`
  - `Clean` (`FeatureTags`): `CF-CODE-NET`, `CF-CODE-SIMPLE`, `CF-SUBREPORT`, `CF-LOOKUP`, `CF-MAP`, `CF-GAUGE`, `CF-INTERACTIVE-SORT`, `CF-RICHTEXT`, `CF-SHARED-DSET`, `CF-SHARED-DS`, `CF-DOCMAP`
- **Crystal Reports rules (`appliesTo: ["Rpt"]`, `5`):**
  - `NeedsReview`: `CR-UNMAPPED`, `CR-NO-EQUIV`, `CR-SUBREPORT-ONDEMAND`
  - `AutoFixed`: `CR-CROSSTAB`, `CR-CHART-TEMPLATE`

### Persistence (`MigrationDbContext` — SQLite WAL, 14 Tables)
Tables: `MigrationRuns`, `CatalogItems`, `ReportRecords`, `FidelityFindings`, `ConversionArtifacts`, `AiVisualVerdicts`, `TransformActions`, `UploadAttempts`, `ValidationResults`, `Approvals`, `PermissionMappings`, `SubscriptionRecords`, `UrlMappings` (indexed on `RunId, SourcePath` and `IX_UrlMappings_SourcePath` for single-query URL shim lookup), and `AuditEvents`.  
`Program.cs` executes `EnsureCreated()`, enables `PRAGMA journal_mode=WAL; PRAGMA busy_timeout=5000;`, deduplicates legacy `CatalogItems`, creates `FidelityFindings` / `ConversionArtifacts` / `AiVisualVerdicts` / `UrlMappings` idempotently with indexes, and applies `EnsureColumnsAsync` (`pragma_table_info` + `ALTER TABLE`) guards for columns added across `MigrationRuns`, `CatalogItems`, `ReportRecords`, `ValidationResults`, and `AiVisualVerdicts`.

---

## 8. Security, Observability & Standalone Tools

- **SecurityMiddleware:** Adds `X-Content-Type-Options: nosniff`, `X-Frame-Options: SAMEORIGIN`, `Referrer-Policy: no-referrer`, `Permissions-Policy`. Enforces optional `BoldReportsMigrate:ApiAccessToken` (`Bearer`, `X-Api-Key`, `?access_token=`) via constant-time check, and double-submit CSRF (`bm_csrf` cookie + `X-BoldMigrate-Csrf` header) on browser mutating `/api/*` requests. Dynamically permits connected `DestinationServerUrl` origin in CSP `connect-src` / `frame-src`.
- **Path, Host & Redirect Safety:** `LocalFolderGuard`, `UploadPathValidator`, `FileSystemStagingStore`, `CrystalConversionService`, `MigrationController.DownloadReportCrystalArtifact`, and `LocalReportDesignerController` block `..`, UNC/device paths, and enforce staging prefix boundaries; `OutboundUrlGuard` blocks link-local and cloud metadata hosts (`169.254.169.254`, etc.) on SSRS, Destination, Azure OpenAI, and Bold Delete URLs; `UrlShimMiddleware` validates redirect targets and resolves paths via `FindUrlMappingBySourcePathAsync`.
- **Secret Isolation & Redaction:** `InMemoryCredentialStore` never writes secrets to SQLite (`InMemory` default or `DpapiLocal` DPAPI/AES-GCM). `CrystalWorkerEnvHelper` forwards Crystal & BYOK AI secrets strictly via child process environment variables. `Redactor` and `CrystalSecretRedactor` scrub passwords, keys, Bearer tokens, connection strings (including `bulk-remap` and `embedded-datasources/remap` responses), and XML `<PassWord>` elements across logs, exports, findings, and support bundles.
- **Standalone Tools:** Local Folder Import (`LocalFolderMigrationService`), Bulk Delete (`BoldDeleteToolController`), Quick Compatibility Scanner (`scanner.html` + `ScannerController` returning tags, parameters, data sources, shared datasets, and matched rule warnings), Settings & Rules (`SettingsController`), and Expression Tester (`GET /api/migration/expression/samples`, `POST /api/migration/expression/evaluate`).
- **Health & Metrics:** `GET /health` returns `Healthy` or `Degraded` across orchestrator heartbeat, SQLite store, staging disk space, and rules loader; OpenTelemetry counters/histograms emit under meter `BoldMigrate` (with worker spans forwarded via OpenTelemetry).
