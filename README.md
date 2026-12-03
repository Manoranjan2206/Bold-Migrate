# Bold Reports Migrate — SSRS, RDL & Crystal Reports Enterprise Migration

Enterprise migration suite for converting and migrating **Microsoft SQL Server Reporting Services (SSRS 2012–2022)**, **Power BI Report Server (PBIRS)**, **offline `.rdl` folders**, and **SAP Crystal Reports (`.rpt`)** estates to **Bold Reports Server** with automated discovery/extraction, 8-phase Crystal conversion & fidelity proving, RDL compatibility classification, local Playwright & Bold Reports validation, dependency-ordered upload, and gated production cutover.

---

## Key Capabilities

### 1. Guided 3-Step Migration Journey

Fresh runs start with a **Migration Type Chooser** (`SSRS Server`, `Crystal Reports (.rpt)`, `Local .RDL Folder`, `Quick .RDL Scan`), then reveal three focused milestones (or resume directly into active runs). Discovery, Crystal conversion, and compatibility assessment complete in **Step 1**; **Step 2** unifies compatibility readiness, dependency verification, Playwright/visual verification, and local editing; **Step 3** publishes and cuts over.

| Step | Name | What it does |
|---|---|---|
| 1 | **Source & Target** | Choose migration type, connect SSRS/PBIRS, ingest Local `.RDL` Folders, or upload/scan **Crystal Reports (`.rpt`)** with preflight readiness & 8-phase out-of-process proving; connect Bold Reports destination |
| 2 | **Assess & Verify** | Review RDL compatibility rules & **Crystal Fidelity Ledger**, verify dependency links, run Playwright render validation, open Local Staged Viewer & Designer (`15.1.17`), compare RDL/Swipe/Pixel/Data Diff & **Crystal Design/Preview/Fidelity/Evidence**, and choose publish scope |
| 3 | **Publish & Cutover** | 4-stage dependency upload, Crystal compliance exports (`converted-rdl.zip`, `fidelity.csv`, `summary.html`, `summary.csv`), readiness gates, delta sync, and URL shim |

Detail by capability:
1. **SSRS / PBIRS Discovery & Remapping:** Auto-probes REST API v2.0 with SOAP `ReportingService2010` fallback (`Windows Integrated`, `WindowsExplicit`, or HTTPS `Basic`), stages `.rdl`/`.rsds`/`.rds`/`.rsd` items read-only, and provides **Bulk Host / Database Remapping** plus live SQL Server credential validation (`TrustServerCertificate` support).
2. **Crystal Reports (`.rpt`) Out-of-Process Conversion & 8-Phase Proving (Windows):**
   - Validates OLE compound `.rpt` files (`SRC-010`) via browser upload (`CrystalUpload`) or recursive local folder discovery (`CrystalFolder`).
   - Runs **Crystal Preflight Readiness** (`/api/sources/preflight`) checking Windows OS, SAP Crystal Reports Runtime `13.0.x` bitness (`x64`/`x86`), `crpe32.dll` STA loadability, worker parity (`BoldMigrate.Workers.Crystal.exe` / `.x86.exe`), Bold Reports license (`BOLD_LICENSE_KEY` / write-only vault), LocalDB, headless browser, `BoldDesignerHost`, and opt-in AI tooling.
   - Executes 8-phase proving (`CrystalRuntime` STA extraction -> `CrystalPreview` -> Ledger registration -> AST Crystal-to-VB expression translation & RDL 2016 + subreport generation -> `BoldRender` expression repair -> RDL DOM verification -> local-only `BoldDesignerHost`/`BoldRender` snapshots -> `DesignComparer` & `ImageComparer` scoring) with zero external demo fallback (`demos.boldreports.com` removed) and strict env-var secret isolation.
3. **Assessment & Fidelity Ledger:** Compatibility scoring against `data/compatibility-rules.json` (`CF-*` and `CR-*`), subreport/dataset/datasource link verification with cycle detection and one-click XML rebinding, plus run- and report-level construct fidelity rollups (`fidelity.csv`, `summary.html`, `reclassify`).
4. **Visual Verify & Local Editing:** Automated headless **Playwright Chromium** validation, local **Bold Reports Viewer & Web Designer (`15.1.17`)** saving edits cleanly to staging, side-by-side **RDL XML Diff**, **Swipe/Side-by-Side/Canvas Pixel-Diff/Data-Diff**, and 4 Crystal compare tabs (`Crystal Design vs RDL`, `Crystal Preview vs Bold`, `Fidelity Ledger`, `Crystal Evidence`).
5. **Migration Pipeline & Cutover:** Strict 4-stage dependency upload (`Folders -> DataSources -> DataSets -> Reports`) with `Skip`/`Overwrite`/`Rename` conflict policies, **Dry-Run Plan**, upload outcome audit, pause/resume/retry, 5 blocking cutover gates + advisory **URL Compatibility Shim** (`/ReportServer` & `/Reports/Pages/Report.aspx`), **Delta Sync**, **Migration Report**, **Diagnostic Support Bundle (ZIP)**, and Crystal exports (`converted-rdl.zip`, `fidelity.csv`, `summary.csv`, `summary.html`, `inventory.csv`, `item-results.json`).

### 2. Standalone Tools & Utilities (`⚙ Settings`)
- **Local Folder Import:** Direct ingestion of local `.rdl`, `.rsds`/`.rds`, and `.rsd` directories with recursive nested category creation and audit output files.
- **Bulk Delete Items:** Standalone cleanup tool for **Reports, Datasets, Data Sources, and Folders** on Bold Reports Server in dependency order.
- **Offline Compatibility Scanner (`/scanner.html` + landing Quick Scan):** In-browser `.rdl` compatibility scanner plus `/api/scanner/analyse`.
- **Settings & Rules:** Runtime `MigrationSettings` (including `Conversion.*` Crystal defaults) and rule inspection.
- **PowerShell Script Parity (`SSRSToBoldReportsMigration.ps1` / `.bat`):** Standalone PowerShell migration runner configured via `Configuration.json`.

---

## Repository & Solution Structure (`BoldMigrate.slnx`)

- `src/BoldMigrate.Core/` (`net10.0`) — Zero-dependency domain models, enums, state machine, error/event catalogues, settings, security validators.
- `src/BoldMigrate.Workers.Protocol/` (`netstandard2.0`) — Shared stdin/stdout JSON-line IPC DTOs between `.NET 10` host and `net48` Crystal worker.
- `src/BoldMigrate.Infrastructure/` (`net10.0`) — SQLite EF Core (`MigrationDbContext`), SSRS REST/SOAP read-only adapters, Crystal folder/OLE adapters, staging, credential vault (`InMemory` / `DpapiLocal`).
- `src/BoldMigrate.Engine/` (`net10.0`) — Orchestrator, Crystal preflight/conversion/export/worker client, transform/rules engine, dependency verifier, upload layer, Playwright & data-diff validation, delta sync.
- `src/BoldMigrate.Api/` (`net10.0`, `AssemblyName=BoldMigrate`) — ASP.NET Core REST API, middleware (`SecurityMiddleware`, `UrlShimMiddleware`), local Bold Reports `15.1.17` preview server, and browser SPA in `wwwroot/`.
- `src/BoldMigrate.Crystal.Engine/` (`net48`) — CRPE/RAS `.rpt` extraction, semantic formula compiler, `Pipeline`, `Ledger`, `ReportJob` 8-phase proving, `DesignComparer`, `ImageComparer`, opt-in AI repair.
- `src/BoldMigrate.Workers.Crystal/` (`net48`, `x64`/`x86`) — Dual-bitness `--worker` host (`BoldMigrate.Workers.Crystal.exe` & `.x86.exe`).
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

### 2. Run with Docker Compose (SSRS / RDL Estates on Linux)

```powershell
docker compose up --build -d
```

Open **`http://localhost:8085`** in your browser. *(Note: Native `.rpt` extraction requires Windows + SAP Crystal Reports Runtime `13.0.x`; run locally on Windows when converting Crystal Reports.)*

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
- **[Architecture Decision Records](docs/decisions/)** — Key technical decisions (`ADR-001` through `ADR-004`).
- **[Agent & Engineer Workspace Instructions](AGENTS.md)** — Repository rules and `.agents/skills/` for engineers and AI agents.
