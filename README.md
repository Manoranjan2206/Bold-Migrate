# Bold Reports Migrate — SSRS, RDL, Crystal, Word & PowerPoint Enterprise Migration

Enterprise migration studio for converting and migrating **Microsoft SQL Server Reporting Services (SSRS 2012–2022)**, **Power BI Report Server (PBIRS)**, **local `.rdl` folders**, **SAP Crystal Reports (`.rpt`)**, **Microsoft Word (`.docx`/`.rtf`)**, and **PowerPoint (`.pptx`)** estates to **Bold Reports Server** with automated discovery/extraction, 8-phase Crystal conversion & fidelity proving, isolated Office worker conversion, RDL compatibility classification, local Playwright & Bold Reports `15.1.17` validation, BYOK AI assistance, dependency-ordered upload, and gated production cutover.

---

## Key Capabilities

### 1. Bold Reports Tool Studio (6 Screens, 6 Core Workflows, 3-Step Pipeline)

The browser UI opens on a **Tool Hub Home** featuring a persistent `64px` top bar (`All Tools ▾` mega-dropdown, active run pill, Light/Dark theme toggle, direct links to Settings & AI Keys, Compatibility Rules, Tools & Settings, and the Workflow Guide), instant search, 4 category pills, and a crisp **6-card (3×2) workflow grid** (keeping operational tools like Bulk Delete and settings/AI keys neatly inside **Tools & Settings** and hiding the SSRS Expression Tester). Picking a migration or conversion workflow opens the focused 3-step pipeline:

| Step | Name | What it does |
|---|---|---|
| 1 | **Source Intake** | Connect SSRS/PBIRS, ingest Local `.RDL` Folders (browser `Select Folder` upload or disk folder browser + unified 3-step scan), upload/scan **Crystal Reports (`.rpt`)** with preflight & `#drawer-crystal-setup`, or convert **Word (`.docx`/`.rtf`)** & **PowerPoint (`.pptx`)**; optional collapsible Target Bold Reports Server accordion |
| 2 | **Assess & Verify** | Interactive 6-KPI filter overview, Data Sources & Embedded Connections vault drawer (`dsMappings`), RDL compatibility rules & Construct Fidelity Ledger, `Export Pack`, Dependency link verification, Playwright render validation, Local Staged Viewer (`Live` / `Sample Data (No DB)`) & Designer (`15.1.17`), Screen 4 Compare/Diff/AI Judge & Crystal AI Recovery modal |
| 3 | **Publish & Cutover** | Pre-Flight Dry-Run & Conflict Policy (`Skip`, `Overwrite`, `Rename`), 4-stage dependency upload, Cutover Readiness Gates (5 blocking + 1 advisory), Delta Sync, indexed URL shim (`/ReportServer`), Compliance Pack downloads (HTML Print Report, `.txt` report, `Support Bundle .zip`, `converted-rdl.zip`, `summary.html`, `fidelity.csv`) |

Detail by capability:
1. **SSRS / PBIRS & Unified Local `.RDL` Folder:** Auto-probes REST API v2.0 with SOAP `ReportingService2010` fallback (`Windows Integrated`, `WindowsExplicit`, or HTTPS `Basic`), stages `.rdl`/`.rsds`/`.rds`/`.rsd` items read-only (including unified `LocalRdlFolder` discovery via `POST .../local-folder/discover` or `POST .../fetch`), and provides **Bulk Host / Database Remapping** plus live SQL Server credential validation (`TrustServerCertificate` support).
2. **Crystal Reports (`.rpt`) Out-of-Process Conversion & 8-Phase Proving (Windows):**
   - Validates OLE compound `.rpt` files (`SRC-010`) via browser upload (`CrystalUpload`) or recursive local folder discovery (`CrystalFolder`).
   - Runs **Crystal Preflight Readiness** (`/api/sources/preflight`) checking Windows OS, SAP Crystal Reports Runtime `13.0.x` bitness (`x64`/`x86`), `crpe32.dll` STA loadability (`SetDllDirectory`), worker parity (`BoldMigrate.Workers.Crystal.exe` / `.x86.exe`), Bold Reports license (`BOLD_LICENSE_KEY` / write-only vault), LocalDB, headless browser, `BoldDesignerHost`, and multi-provider AI readiness.
   - Executes 8-phase proving (`CrystalRuntime` STA extraction -> `CrystalPreview` -> Ledger registration -> AST Crystal-to-VB expression translation & RDL 2016 + subreport generation -> `BoldRender` expression repair -> RDL DOM verification -> local-only `BoldDesignerHost`/`BoldRender` snapshots -> `DesignComparer` & `ImageComparer` scoring) with configurable Evidence Tiers (`full`, `essential`, `none`) and 5% clean control proving selection (`crystal/proof-selection`).
3. **Word (`.docx`/`.rtf`) & PowerPoint (`.pptx`) In-App Isolated Conversion (Cross-Platform):**
   - Validates OOXML/CFBF/RTF containers (`OfficeDocumentValidator`), stages uploaded documents (`POST .../office/upload?sourceKind=`), and converts in-process via isolated `AssemblyLoadContext` plugin libraries (`BoldMigrate.Workers.Word.dll` and `BoldMigrate.Workers.Ppt.dll` staged under `office-workers/word/` and `office-workers/ppt/`) with construct-level Fidelity Ledgers and shared `Export Pack` outputs.
4. **Assessment, Visual Verify, Local Editing & BYOK AI:** Compatibility scoring against 18 rules in `data/compatibility-rules.json` (`CF-*` and `CR-*`), subreport/dataset/datasource link verification with cycle detection and one-click XML rebinding, headless **Playwright Chromium** validation, local **Bold Reports Viewer (`Live` / `Sample Data (No DB)`) & Web Designer (`15.1.17`)**, Screen 4 comparison (`Swipe Slider`, `Side-by-Side`, `Pixel Diff` with `Fit`/`100%` zoom, `RDL XML Diff`, `Data Diff`, Crystal `Design Proof`/`Preview Pages`/`Evidence`/`Fidelity Ledger`), on-demand SSRS **Viewer Match (AI)**, and multi-provider **Crystal AI Recovery** (`Anthropic`, `OpenAI`, `Google Gemini` `gemini-3.8-flash` via `x-goog-api-key`, `Azure OpenAI` HTTPS).
5. **Migration Pipeline & Cutover:** Strict 4-stage dependency upload (`Folders -> DataSources -> DataSets -> Reports`) with `Skip`/`Overwrite`/`Rename` conflict policies, **Dry-Run Plan**, upload outcome audit, pause/resume/retry, 5 blocking cutover gates + advisory indexed **URL Compatibility Shim** (`/ReportServer` & `/Reports/Pages/Report.aspx` backed by `IX_UrlMappings_SourcePath`), **Delta Sync**, formatted **HTML Print Report** (`/report-pdf?format=html` / `/report-summary`), **Plain-Text Report** (`/report-pdf`), **Diagnostic Support Bundle (ZIP)**, and converted exports (`converted-rdl.zip`, `fidelity.csv`, `summary.csv`, `summary.html`, `inventory.csv`, `item-results.json`).

### 2. Tools & Settings Studio (Screen 6 — `268px` Rail)
- **Tools & Utilities:** **Quick `.RDL` Compatibility Scanner** (`/scanner.html` + in-studio Deep Server Analysis via `POST /api/scanner/analyse`), **Local `.RDL` Folder** overrides, **Data Sources & Bulk Remap**, and **Bold Reports Bulk Delete** (`Report`, `Dataset`, `Datasource`, `Folder` in dependency order).
- **Settings & AI Key Views:** **Engine & Upload Tuning**, **Crystal & Document Conversion Defaults** (where `ConversionTimeoutSeconds` governs both Crystal and Office workers), **AI Review Providers (BYOK)**, **Compatibility Rules (18)** (`/api/settings/rules`), and **Diagnostics & Health** (`/health`).
- **PowerShell Script Parity (`SSRSToBoldReportsMigration.ps1` / `.bat`):** Standalone PowerShell migration runner configured via `Configuration.json`.

---

## Repository & Solution Structure (`BoldMigrate.slnx`)

- `src/BoldMigrate.Core/` (`net10.0`) — Zero-dependency domain models, enums, state machine, error/event catalogues, settings, security validators.
- `src/BoldMigrate.Workers.Protocol/` (`netstandard2.0`) — Shared stdin/stdout JSON-line IPC DTOs for Crystal and Office (`Word` / `PowerPoint`) workers.
- `src/BoldMigrate.Infrastructure/` (`net10.0`) — SQLite EF Core (`MigrationDbContext`), SSRS REST/SOAP read-only adapters, Crystal folder/OLE adapters, staging, credential vault (`InMemory` / `DpapiLocal`).
- `src/BoldMigrate.Engine/` (`net10.0`) — Orchestrator, Crystal & Office conversion/worker/export services, transform/rules engine, dependency verifier, upload layer, Playwright & data-diff validation, BYOK AI vision & restructure services, delta sync.
- `src/BoldMigrate.Api/` (`net10.0`, `AssemblyName=BoldMigrate`) — ASP.NET Core REST API, middleware (`SecurityMiddleware`, `UrlShimMiddleware`), local Bold Reports `15.1.17` preview server, and Bold Reports Tool Studio SPA in `wwwroot/`.
- `src/BoldMigrate.Crystal.Engine/` (`net48`) — CRPE/RAS `.rpt` extraction, semantic formula compiler, `Pipeline`, `Ledger`, `ReportJob` 8-phase proving, `DesignComparer`, `ImageComparer`, opt-in AI repair.
- `src/BoldMigrate.Workers.Crystal/` (`net48`, `x64`/`x86`) — Dual-bitness `--worker` host (`BoldMigrate.Workers.Crystal.exe` & `.x86.exe`).
- `src/BoldMigrate.Workers.Office.Shared/` — Shared Office converter shell (`OfficeWorkerShell`, redaction, fidelity status mapping) linked by Word and PowerPoint plugins.
- `src/BoldMigrate.Workers.Word/` & `src/BoldMigrate.Workers.Ppt/` (`net10.0`) — Isolated class-library converter plugins loaded in-process through `OfficePluginLoadContext` (`AssemblyLoadContext`), built automatically alongside `BoldMigrate.Api`.
- `src/BoldMigrate.Crystal.Tools/` — Out-of-process tools (`CrystalPreview`, `BoldRender`, `BoldDesignerHost`, opt-in `AiAssistant`/`RptToRdlAi`).
- `src/BoldMigrate.Crystal.Assemblies/` — Prebuilt SAP Crystal & Bold Reports `net48` reference DLLs.
- `tests/` — Five xUnit suites: `BoldMigrate.Core.Tests`, `BoldMigrate.Engine.Tests`, `BoldMigrate.Api.Tests`, `BoldMigrate.Crystal.Engine.Tests`, `BoldMigrate.Crystal.Worker.Tests`.

---

## Getting Started

### 1. Build & Run Locally (.NET 10 SDK)

```powershell
# Build full solution (x64 Crystal worker/tools + .NET 10 web app)
dotnet build BoldMigrate.slnx

# Optional on Windows: build x86 Crystal worker & tools for 32-bit SAP CRRuntime parity
dotnet build src/BoldMigrate.Workers.Crystal/BoldMigrate.Workers.Crystal.csproj --configuration Release -p:Platform=x86
dotnet build src/BoldMigrate.Crystal.Tools/BoldRender/BoldRender.csproj --configuration Release -p:Platform=x86
dotnet build src/BoldMigrate.Crystal.Tools/CrystalPreview/CrystalPreview.csproj --configuration Release -p:Platform=x86

# Launch the web console
dotnet run --project src/BoldMigrate.Api/BoldMigrate.Api.csproj --urls http://localhost:5000
```

Open **`http://localhost:5000`** in your browser (Workflow Guide: `/workflow-guide.html`, Offline Scanner: `/scanner.html`, Health: `/health`).

### 2. Run with Docker Compose (SSRS, Local RDL, Word & PowerPoint Estates on Linux)

```powershell
docker compose up --build -d
```

Open **`http://localhost:8085`** in your browser. The multi-stage `Dockerfile` publishes `BoldMigrate.Api` together with isolated `office-workers/word` and `office-workers/ppt` plugin directories. *(Note: Native `.rpt` extraction requires Windows + SAP Crystal Reports Runtime `13.0.x`; run locally on Windows when converting Crystal Reports.)*

### 3. Run Automated Tests

```powershell
dotnet test BoldMigrate.slnx
```

### 4. Run PowerShell Migration Script

See [SSRSToBoldReportsMigration.md](SSRSToBoldReportsMigration.md) for prerequisites and [Configuration.json](Configuration.json) setup:
```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File .\SSRSToBoldReportsMigration.ps1
```

---

## Documentation & Engineering Guides

- **[Application & System Specification](docs/application-spec.md)** — Authoritative specification of the implemented SSRS + Crystal `.rpt` system, architecture, state machines, and features.
- **[REST API Reference](docs/api-reference.md)** — Complete endpoint, payload, Crystal conversion/fidelity/export, CSRF, and authentication reference.
- **[Deployment, Configuration & Operations](docs/deployment-and-operations.md)** — Crystal runtime requirements, licensing, `Conversion.*` settings bounds, Docker, Playwright setup, security hardening, health checks, and error/event catalogues.
- **[Developer Onboarding Guide](docs/developer-guide.md)** — Solution DAG, coding invariants, schema upgrades, dual-bitness builds, and extension workflows.
- **[Windows Desktop App & Packaging Specification](docs/desktop-app-and-packaging-spec.md)** — Proposed WPF + WebView2 desktop release: install layout, server-core refactor, session token, optional data-source extensions, and the Crystal add-on MSI.
- **[Architecture Decision Records](docs/decisions/)** — Key technical decisions (`ADR-001` through `ADR-009`).
- **[Agent & Engineer Workspace Instructions](AGENTS.md)** — Repository rules and `.agents/skills/` for engineers and AI agents.
