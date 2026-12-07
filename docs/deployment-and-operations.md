# Bold Reports Migrate — Deployment, Configuration & Operations Guide

## 1. Running Locally

```powershell
dotnet run --project src/BoldMigrate.Api/BoldMigrate.Api.csproj --urls http://localhost:5000
```

Open `http://localhost:5000` in your browser:
- Migration Studio Console: `http://localhost:5000/`
- Compatibility Scanner: `http://localhost:5000/scanner.html`
- Workflow & Features Guide: `http://localhost:5000/workflow-guide.html`
- Health endpoint: `http://localhost:5000/health`

### Playwright Browser Dependency (Step 3 Automated Validation)
Step 3 uses `Microsoft.Playwright` (`1.65.1`) with headless Chromium. If Chromium is not already installed on the host, `RenderValidationEngine` attempts `Microsoft.Playwright.Program.Main(["install", "chromium"])` automatically on first run, or you can pre-install it:

```powershell
pwsh src/BoldMigrate.Api/bin/Debug/net10.0/playwright.ps1 install chromium
```

### Crystal Reports (.rpt) Runtime Prerequisites (Windows Only)
Converting SAP Crystal Reports (`.rpt`) files relies on native Windows print-engine libraries (`crpe32.dll`) and `.NET Framework 4.8` out-of-process worker binaries (`BoldMigrate.Workers.Crystal.exe` / `BoldMigrate.Workers.Crystal.x86.exe`):
1. **Windows OS:** `.rpt` extraction and conversion run only on Windows. Running Crystal preflight or conversion on Linux/Docker returns `CRY-001` cleanly (`Ready: false`) without impacting SSRS or `.rdl` workflows.
2. **SAP Crystal Reports Runtime (`CRRuntime` `13.0.x`):** Install either `CRRuntime_64bit` (`x64`) or `CRRuntime_32bit` (`x86`) so `CrystalDecisions.CrystalReports.Engine` is registered in the Windows `.NET Framework` GAC and `crpe32.dll` loads cleanly on an STA thread.
3. **Worker Bitness Parity (`CRY-003`):**
   - `CrystalWorkerLocator` searches `BOLDMIGRATE_CRYSTAL_WORKER_DIR`, `<AppBase>/crystal-worker/`, `<AppBase>/`, and repository `bin/` directories (probing `Debug` before `Release` in `Debug` builds, and resolving `x64` and `x86` independently so an `x86`-only folder never shadows `x64` in a sibling directory) for both `BoldMigrate.Workers.Crystal.exe` (`x64`) and `BoldMigrate.Workers.Crystal.x86.exe` (`x86`).
   - `CrystalWorkerHost.TryLoadNativeLibrarySta` scopes `SetDllDirectory` around `LoadLibrary` on `crpe32.dll` so native CRRuntime sibling DLLs resolve cleanly, and `CrystalWorkerHost` enforces UTF-8 stdin and strips any leading `\uFEFF` BOM.
   - If the installed `CRRuntime` is 32-bit, build and deploy the `x86` worker & tools (`-p:Platform=x86`); `CrystalPreflightService` and `CrystalConversionService` automatically route jobs to the `x86` executable matching the detected runtime bitness.
4. **Optional Tooling for Full 8-Phase Proving:**
   - **Bold Reports License (`LIC-001`):** Required by `Bold.Licensing` to validate converted RDL output and render Bold snapshots. Configure via Step 1 **Crystal Setup & DB Logons** (`POST /api/migration/runs/{id}/crystal/credentials`) or `BOLD_LICENSE_KEY` (`BOLD_LICENSE_OFFLINE=1` for air-gapped environments); `LicenseValidator` also supports an optional `.env` file beside the worker for standalone CLI usage.
   - **.NET 8+ Runtime & Edge/Chrome:** Required for `BoldDesignerHost.exe` (`Conversion.DesignerMode = auto/host`) and optional `RptToRdlAi.exe`. If omitted, set `Conversion.DesignerMode = none` (or `auto` falls back gracefully).
   - **SQL Server LocalDB (Optional):** Used by Phase 2 CSV sample-data seeding (`CrystalPreview.exe`) when reports reference CSV folders (`Conversion.DataFolders`).

### Word (.docx) & PowerPoint (.pptx) Converter Workers
Word and PowerPoint conversion runs out-of-process in two `net10.0` worker executables (`BoldMigrate.Workers.Word` and `BoldMigrate.Workers.Ppt`, see ADR-007). They need no SAP runtime, no GAC registration and no license beyond the Bold Reports key already used for RDL validation:
- **Isolated Subdirectories (`CopyOfficeWorkersIfBuilt`):** `BoldMigrate.Api.csproj` copies built Word and PowerPoint outputs into separate `office-workers/word/` and `office-workers/ppt/` subdirectories (and `Dockerfile` publishes them into `/app/publish/office-workers/word` and `/app/publish/office-workers/ppt`). Keep them separate — Word links Syncfusion `16.1200.x` assemblies while PowerPoint uses Syncfusion `28.2.3` NuGet packages.
- **Cross-Platform Discovery (`OfficeWorkerLocator` & `OfficeWorkerClient`):** Searches an explicit directory, `BOLDMIGRATE_OFFICE_WORKER_DIR`, `<AppBase>/office-workers/{word,ppt}`, `<AppBase>`, and repository `src/BoldMigrate.Workers.{Word,Ppt}/bin/{Debug|Release}` directories (probing `Debug` before `Release` in `Debug` builds). Locates Word and PowerPoint independently across Windows `.exe`, Linux extensionless apphost (`chmod 0755`), and `.dll` fallback (`dotnet <worker.dll> --worker`).
- **Linux Native Assets & UTF-8 Stdin:** `BoldMigrate.Workers.Word` ships `SkiaSharp.NativeAssets.Linux`, `BoldMigrate.Workers.Ppt` ships `SkiaSharp.NativeAssets.Linux` + `HarfBuzzSharp.NativeAssets.Linux`, and `OfficeWorkerShell` enforces UTF-8 `Console.InputEncoding` while stripping leading `\uFEFF` BOMs.
- If a required worker is missing, the run is blocked with `OFC-004` rather than failing obscurely; SSRS, `.rdl` and Crystal workflows are unaffected.
- Upload ceilings are 100 MB per document and 400 MB per batch, enforced in both `MigrationController` and `OfficeConversionService`.

---

## 2. Running in Docker (SSRS, Local RDL, Word & PowerPoint Estates)

The repository ships a multi-stage `Dockerfile` (`.NET 10 SDK` build -> `aspnet:10.0` runtime with `gss-ntlmssp`, `libgdiplus`, `fonts-liberation`, Chromium system dependencies, non-root `boldmigrate` user, and pre-installed Playwright Chromium) and `docker-compose.yml`:

```powershell
docker compose up --build -d
```

- **Published Layout:** `Dockerfile` copies `converters/` and `src/` into the build stage, publishes `BoldMigrate.Api` (`/p:UseAppHost=false`) alongside both `BoldMigrate.Workers.Word` (`/app/publish/office-workers/word`) and `BoldMigrate.Workers.Ppt` (`/app/publish/office-workers/ppt`), and sets `chmod 0755` on both Linux apphosts.
- Exposed host port: `8085` -> container `8080` (`http://localhost:8085`).
- Persistent volumes:
  - `boldmigrate_data` -> `/app/data` (`boldmigrate.db`, `settings.json`, optional encrypted `credentials.vault` / `credentials.key`)
  - `boldmigrate_staging` -> `/app/staging` (run-scoped staged definitions, `__originals/`, `__sources/`, screenshots, `_designer-cache/`)
  - `boldmigrate_logs` -> `/app/logs` (`boldmigrate-yyyyMMdd.log`)
- **Container-to-Host Networking:** `HostResolver.Resolve()` automatically rewrites `localhost` and `127.0.0.1` URLs to `host.docker.internal` when `DOTNET_RUNNING_IN_CONTAINER=true` or `/.dockerenv` exists, allowing containerized Bold Reports Migrate to reach host-hosted SSRS and Bold Reports instances.
- **Note on Crystal in Linux Containers:** Because SAP Crystal Reports Runtime `crpe32.dll` is Windows-only, use Windows deployment (`dotnet run` / Windows Service / Windows host) when converting `.rpt` files. Linux Docker containers run SSRS, Local `.rdl` Folder, Word (`.docx`/`.rtf`), PowerPoint (`.pptx`), Quick Scan, Expression Tester, Bulk Delete, and URL Shim features.

---

## 3. Configuration (`BoldReportsMigrate` Section)

Settings are bound from `appsettings.json`, environment variables (`BoldReportsMigrate__...`), and overridden at runtime by `settings.json` in the resolved data directory (`SettingsController`).

> **Renamed section.** The product was renamed to Bold Reports Migrate and the configuration section
> with it. The former `BoldMigrate` section is still bound first, so an existing `appsettings.json`
> or an existing set of `BoldMigrate__*` environment variables keeps working with no change. A key
> present under both names resolves to the `BoldReportsMigrate` one. The wire-level identifiers are
> deliberately unchanged: the `X-BoldMigrate-Csrf` header, the `bm_csrf` cookie, the `BoldMigrate`
> assembly name, `boldmigrate.db`, the `boldmigrate` health-check name and the `boldmigrate_*`
> metric names all stay as they are.

### Core Engine, Validation, Security & Shim Settings

| Key | JSON Property | Default | Bounds / Notes |
|---|---|---|---|
| `Enabled` | `BoldReportsMigrate.Enabled` | `true` | Enables/disables module behavior |
| `StagingRootPath` | `Staging.RootPath` | `/migrations` (or `/app/staging` in Docker) | Base folder for run staging and `_designer-cache` |
| `StagingDeleteOnClose` | `Staging.DeleteOnClose` | `true` | Deletes run staging & `_designer-cache` on cutover/abandon |
| `DatabasePath` | `DatabasePath` | `/app/data/boldmigrate.db` (if `/app/data` exists) | SQLite database file path |
| `LogsPath` | `LogsPath` | `<base>/logs` | Daily `boldmigrate-yyyyMMdd.log` output directory |
| `ExtractionPreferredApi` | `Extraction.PreferredApi` | `Auto` | `Auto`, `RestV2`, or `Soap2010` |
| `ExtractionTimeoutSeconds` | `Extraction.TimeoutSeconds` | `100` | Clamped `30..600` |
| `ExtractionMaxParallel` | `Extraction.MaxParallel` | `4` | Clamped `1..16` |
| `TransformMaxAutoFixAttempts` | `Transform.MaxAutoFixAttempts` | `3` | Clamped `1..5` |
| `TransformRulesUrl` | `Transform.RulesUrl` | `rules.json` | Path/URL fallback; probes `data/compatibility-rules.json` upward |
| `TransformRulesRefreshHours` | `Transform.RulesRefreshHours` | `24` | Clamped `1..720` |
| `UploadMaxParallel` | `Upload.MaxParallel` | `4` | Clamped `1..16` |
| `UploadMaxAttempts` | `Upload.MaxAttempts` | `3` | Clamped `1..10` |
| `UploadConflictPolicy` | `Upload.ConflictPolicy` | `Skip` | `Skip`, `Overwrite`, or `Rename` |
| `UploadRetryBackoffSeconds` | `Upload.RetryBackoffSeconds` | `[2, 8, 30]` | Fixed retry intervals |
| `ValidationDataAccuracyThreshold` | `Validation.DataAccuracyThreshold` | `99.5` | Clamped `90.0..100.0` |
| `ValidationVisualSimilarityThreshold` | `Validation.VisualSimilarityThreshold` | `95.0` | Clamped `80.0..100.0` |
| `ValidationPixelTolerance` | `Validation.PixelTolerance` | `2` | Clamped `0..10` |
| `ValidationSampleRowLimit` | `Validation.SampleRowLimit` | `10000` | Clamped `100..1000000` |
| `ValidationRenderTimeoutSeconds` | `Validation.RenderTimeoutSeconds` | `60` | Clamped `15..600` |
| `ValidationMaxParallel` | `Validation.MaxParallel` | `2` | Clamped `1..8` |
| `ValidationRenderDpi` | `Validation.RenderDpi` | `96` | `96` or `150` |
| `LoggingRetentionDays` | `Logging.RetentionDays` | `90` | Clamped `7..365` |
| `PreviewAllowUntrustedSqlCert` | `Preview.AllowUntrustedSqlCert` | `false` | Appends `TrustServerCertificate=True` for non-loopback SQL preview/validation when enabled |
| `UrlShimEnabled` | `UrlShim.Enabled` | `false` | Enables `/ReportServer` & `/Reports/Pages/Report.aspx` redirection |
| `UrlShimListenPath` | `UrlShim.ListenPath` | `/ReportServer` | Cannot be `/`, `/api`, `/api/*`, or `/health` |
| `AllowedOrigins` | `AllowedOrigins` | `[]` | Empty = same-origin only (no wildcard CORS) |
| `AllowedLocalFolderRoots` | `AllowedLocalFolderRoots` | `[]` | Optional parent directory allowlist for Local Folder Import & Crystal Folder Discovery |
| `AllowedSourceHosts` | `AllowedSourceHosts` | `[]` | Optional host allowlist for SSRS/Destination outbound HTTP; blocks metadata IPs unconditionally |
| `ApiAccessToken` | *(not serialized)* | `""` | Optional static Bearer / `X-Api-Key` token protecting `/api/*` |

### Crystal & Office Conversion Settings (`Conversion.*`)

| Key | JSON Property | Default | Bounds / Notes |
|---|---|---|---|
| `ConversionKeepEvidence` | `Conversion.KeepEvidence` | `true` | Retains `report.html`, extraction XML, PNG snapshots, CSV checks |
| `ConversionEvidence` | `Conversion.Evidence` | `"full"` | `"full"`, `"essential"`, or `"none"` (omitted measurements record `-1` / absent, never zero) |
| `ConversionMaxParallel` | `Conversion.MaxParallel` | `0` (auto) | `0` = auto (memory/CPU/evidence for Crystal; `2..8` from `ProcessorCount / 2` for Office); explicit values clamped `1..16` |
| `ConversionPerReportBudgetMb` | `Conversion.PerReportBudgetMb` | `1600` | Clamped `256..8192` MB used for Crystal auto parallelism |
| `ConversionTimeoutSeconds` | `Conversion.TimeoutSeconds` | `600` | Clamped `60..3600` per report/document — **governs both Crystal and Office (Word & PowerPoint) workers** |
| `ConversionDesignerMode` | `Conversion.DesignerMode` | `"auto"` | `"auto"`, `"host"`, `"desktop"`, or `"none"` (`"online"` fallback removed) |
| `ConversionDesignerSeconds` | `Conversion.DesignerSeconds` | `90` | Clamped `15..600` |
| `ConversionComparePreview` | `Conversion.ComparePreview` | `"auto"` | `"auto"`, `"true"`, or `"false"` |
| `ConversionPreviewPages` | `Conversion.PreviewPages` | `2` | Clamped `1..20` pages rasterized & compared |
| `ConversionDesignImageMatch` | `Conversion.DesignImageMatch` | `0.96` | Clamped `0.50..1.00` ink F1 threshold |
| `ConversionPreviewMatch` | `Conversion.PreviewMatch` | `0.75` | Clamped `0.10..1.00` preview ink F1 threshold |
| `ConversionPreviewRadius` | `Conversion.PreviewRadius` | `4` | Clamped `0..12` pixel tolerance dilation radius |
| `ConversionAcceptRate` | `Conversion.AcceptRate` | `95` | Clamped `50..100`% (`ACCEPTED` verdict bar) |
| `ConversionDesignTarget` | `Conversion.DesignTarget` | `98` | Clamped `50..100`% |
| `ConversionExpressionLoops` | `Conversion.ExpressionLoops` | `5` | Clamped `0..10` Phase 5 repair passes |
| `ConversionExpressionBisectBudget` | `Conversion.ExpressionBisectBudget` | `20` | `0` = unlimited, otherwise clamped `4..200` renders per bisection |
| `ConversionMarkerStyle` | `Conversion.MarkerStyle` | `"Visible"` | `"Visible"`, `"Annotation"`, or `"None"` |
| `ConversionRepairExpressions` | `Conversion.RepairExpressions` | `true` | Enables Phase 5 `BoldRender` expression repair |
| `ConversionAiEnabled` | `Conversion.AiEnabled` | `false` | **Opt-in** AI repair loop via `RptToRdlAi.exe` |
| `Conversion.AiModel` (`ConversionAiModel`) | `Conversion.AiModel` | `"claude-opus-5-5"` | Default Crystal worker AI model when not overridden by `Ai.Visual.*` |
| `ConversionAiAttempts` | `Conversion.AiAttempts` | `3` | `0` maps to `3`; otherwise clamped `1..10` AI iterations |
| `ConversionAiBudgetSeconds` | `Conversion.AiBudgetSeconds` | `900` | Clamped `60..3600` wall-clock ceiling for the Crystal AI repair loop |
| `ConversionAiStall` | `Conversion.AiStall` | `3` | Clamped `1..10` non-improving stop threshold |
| `ConversionAiImages` | `Conversion.AiImages` | `true` | Sends page-1 snapshots when `AiEnabled` is `true` |
| `ConversionDataFolders` | `Conversion.DataFolders` | `null` | Optional `;`-delimited sample data/CSV paths |

### On-Demand BYOK AI Review & Crystal Recovery (`Ai.*`)

| Key | JSON Property | Default | Bounds / Notes |
|---|---|---|---|
| `AiVisualProvider` | `Ai.Visual.Provider` | `"anthropic"` | `"anthropic"`, `"openai"`, `"gemini"`, or `"azure-openai"` |
| `AiVisualModel` | `Ai.Visual.Model` | `null` | Empty uses shipped default (`claude-sonnet-5-5`, `gpt-4o`, `gemini-3.8-flash`, or Azure deployment) |
| `AiVisualEndpoint` | `Ai.Visual.Endpoint` | `null` | Azure OpenAI HTTPS endpoint only (checked by `OutboundUrlGuard.Check` at save and call time) |
| `AiVisualDeployment` | `Ai.Visual.Deployment` | `null` | Azure OpenAI deployment name |
| `AiVisualTimeoutSeconds` | `Ai.Visual.TimeoutSeconds` | `90` | Clamped `10..600` |
| `AiVisualMaxPerRun` | `Ai.Visual.MaxPerRun` | `25` | Clamped `1..500` |
| `AiMaxImageEdge` | `Ai.MaxImageEdge` | `1568` | Clamped `256..4096` px |
| `AiAllowLocalClaudeKey` | `Ai.AllowLocalClaudeKey` | `true` | Checks `ANTHROPIC_API_KEY` or `~/.claude/settings.json` (never reads `.credentials.json`) |
| `AiAllowLocalClaudeHelper` | `Ai.AllowLocalClaudeHelper` | `true` | Permits running `apiKeyHelper` from `~/.claude/settings.json` when `AiAllowLocalClaudeKey` is `true` |

### Licensing & Optional AI Privacy Disclosure
- **Bold Reports Licensing (`BOLD_LICENSE_KEY`, `BOLD_LICENSE_OFFLINE`):** Required for Phase 5–7 Crystal RDL validation and preview rendering. Keys stored through the UI are held write-only in `ICredentialStore` (`InMemory` or encrypted `DpapiLocal`) and forwarded only into child worker `ProcessStartInfo.Environment` (`CrystalWorkerEnvHelper`). Set `IsOfflineKey = true` / `BOLD_LICENSE_OFFLINE=1` for offline validation without internet access.
- **Opt-In BYOK AI (`Viewer Match (AI)` & `Crystal AI Recovery`):** Disabled by default and triggered **only on demand**. Keys live solely in `ICredentialStore` (never SQLite, `settings.json`, logs, or query strings — Google Gemini uses the `x-goog-api-key` header). When invoked for SSRS **Viewer Match (AI)**, only rendered page PNGs go to the selected provider (`Anthropic`, `OpenAI`, `Gemini`, or `Azure OpenAI`). When invoked for **Crystal AI Recovery**, extraction XML and RDL go to `RptToRdlAi.exe` via `CrystalWorkerEnvHelper` (Designer PNGs are never sent). Leave keys unconfigured and `Conversion.AiEnabled = false` for 100% air-gapped operation.
- **No Online Demo Egress:** The legacy `"online"` (`demos.boldreports.com`) designer mode is permanently removed; RDL definitions never leave the host for snapshotting.

---

## 4. Security Hardening & SQLite Schema Upgrades

### Security Hardening Checklist
1. **Always terminate TLS (HTTPS)** in front of Bold Reports Migrate when used outside `localhost`, especially when sending SSRS Basic credentials, SQL passwords, database logons, or license/API keys.
2. **Set `BoldReportsMigrate__ApiAccessToken`** in shared or non-local environments so `/api/*` endpoints reject unauthenticated callers (`401`).
3. **Restrict `BoldReportsMigrate__AllowedLocalFolderRoots`** in server deployments so Local Folder Import and Crystal Folder Discovery cannot browse arbitrary host directories.
4. **Keep `Staging.DeleteOnClose` = `true`** and `InMemory` credential mode for single-sitting migrations so customer `.rdl`/`.rpt` files and secrets are cleared at cutover/abandon.
5. **Do not expose Bold Reports Migrate publicly:** It has no built-in multi-user login UI; run it on a trusted administrative workstation or behind an authenticated reverse proxy.

### SQLite Schema Evolution (`MigrationDbContext` + `Program.cs`)
On startup, `Program.cs` runs `EnsureCreated()`, enables WAL mode (`PRAGMA journal_mode=WAL; PRAGMA busy_timeout=5000;`), creates `FidelityFindings`, `ConversionArtifacts`, `AiVisualVerdicts`, and `UrlMappings` (with `IX_UrlMappings_RunId_SourcePath` and `IX_UrlMappings_SourcePath`) idempotently (`CREATE TABLE IF NOT EXISTS` + indexes), and runs `EnsureColumnsAsync` (`pragma_table_info` + `ALTER TABLE`) for backward-compatible upgrades of existing `boldmigrate.db` files:
- `MigrationRuns`: `SourceKind`, `SourceFolderPath`, `ConversionPhaseSummary`
- `CatalogItems`: `SourceFormat`, `SourceContentHash`, `ConvertedRelativePath`
- `ReportRecords`: `LocalEditUtc`, `LocalEditPendingUpload`, `FeatureTags`, `ConversionOutcome`, `ConversionVerdict`, `ConversionRate`, `MappingRate`, `ExpressionRate`, `DesignRate`, `PreviewRate`, `ConversionSummary`, `ConversionDurationMs`, `FidelityMapped`, `FidelityApproximated`, `FidelityNoEquivalent`, `FidelityUnmapped`, `FidelityNotApplicable`
- `ValidationResults`: `RenderStatus`, `RenderDurationMs`, `ScreenshotRelativePath`, `ErrorMessage`
- `AiVisualVerdicts`: `LayoutSimilarity`, `ContentSimilarity`, `SourceDataPoints`, `MatchedDataPoints`, `DataComplete`, `MissingDataJson`

---

## 5. Observability, Errors, Event Codes & Support Bundle

### Health Check (`GET /health`)
`MigrationHealthChecks` checks:
- Orchestrator heartbeat age (`<= 300s`)
- SQLite store readability (`ListRunsAsync`)
- Staging volume free space (`>= 500 MB`)
- Compatibility rules load (`CompatibilityRulesLoader.LoadRules()`)

Degraded checks return `Degraded` (HTTP 200 in default ASP.NET Core configuration) with component metadata in `data`, never bringing down the host as `Unhealthy`.

### Error Catalogue Quick Reference (`ErrorCatalogue.cs`)
- `SRC-001`..`SRC-010`: Source SSRS unreachable, 401/403, Kerberos double-hop (`SRC-004`), SSRS 2016 `/api/v1.0` fallback (`SRC-005`), unsupported SSRS 2008 (`SRC-006`), Basic auth over plain HTTP blocked (`SRC-007`), custom security extension (`SRC-008`), throttling (`SRC-009`), invalid `.rpt` OLE compound document skipped (`SRC-010`).
- `CRY-001`..`CRY-004`: Non-Windows host (`CRY-001`), SAP Crystal runtime missing from GAC (`CRY-002`), missing worker binary matching runtime bitness (`CRY-003`), `crpe32.dll` STA load failure (`CRY-004`).
- `OFC-001`..`OFC-004`: Uploaded Word/PowerPoint document unreadable, corrupt, password-protected or renamed from another format (`OFC-001`); converter produced no RDL definition (`OFC-002`); Office worker process faulted, timed out or exited unexpectedly (`OFC-003`); no Office worker executable found (`OFC-004`, set `BOLDMIGRATE_OFFICE_WORKER_DIR`).
- `AI-001`..`AI-004`: AI key not configured (`AI-001`); provider refused request (`AI-002`); provider unreachable/timeout (`AI-003`); AI restructure not applied (`AI-004`).
- `LIC-001`: Bold Reports license key missing, expired, or invalid for Crystal RDL validation.
- `DST-001`..`DST-004`: Bold Reports 401/403/400/quota failures.
- `CRED-001`..`CRED-003`: Database connection test failure, unparseable connection string, vault failure.
- `XFRM-001`..`XFRM-004`: Invalid RDL XML, auto-fix exhausted, blocked rule fired, compatibility rules load failure.
- `VALD-001`..`VALD-005`: Source/destination render failure, page count mismatch, font gap, substituted parameter.
- `SYS-001`..`SYS-004`: Staging permission/disk errors, orchestrator crash recovery, concurrent run conflict.

### Catalogued Event Codes (`EventCodes.cs`)
- **Run & Connection:** `RUN-START`, `RUN-RESUME`, `RUN-STEP`, `RUN-ABANDON`, `RUN-COMPLETE`, `CONN-PROBE`, `CONN-OK`, `CONN-FAIL`, `CONN-FALLBACK`
- **Discovery & Transform:** `DISC-START`, `DISC-COMPLETE`, `DISC-ITEM`, `DISC-DOWNLOAD`, `DISC-SKIP`, `DISC-THROTTLE`, `DISC-PARTIAL`, `DISC-ERROR`, `XFRM-START`, `XFRM-COMPLETE`, `XFRM-RULE`, `XFRM-ATTEMPT`, `XFRM-GIVEUP`, `XFRM-BLOCK`, `XFRM-RULES-LOAD`, `XFRM-RULES-STALE`, `XFRM-ERROR`
- **Conversion & Fidelity (Crystal, Word & PowerPoint):** `CONV-START`, `CONV-DONE`, `CONV-PASSTHROUGH`, `CONV-GAPS`, `CONV-FAIL`, `CONV-TIMEOUT`, `CONV-PREFLIGHT` (Crystal only), `CONV-AI-ATTEMPT` (Crystal only), `CONV-AI-RESTRUCTURE`, `CONV-AI-RESTRUCTURE-FAIL`, `CONV-AI-RESTRUCTURE-ACCEPT`, `CONV-AI-RESTRUCTURE-REVERT` (on-demand AI restructure, ADR-008), `FID-RECORDED`
- **Upload, Validation, Cutover & Security:** `UPLD-STAGE`, `UPLD-ITEM`, `UPLD-RETRY`, `UPLD-FAIL`, `UPLD-DUPLICATE`, `UPLD-PAUSE`, `UPLD-RESUME`, `UPLD-PAUSED`, `UPLD-GATE-SKIP`, `UPLD-ERROR`, `RETRY-ERROR`, `VALD-CALIBRATE`, `VALD-FONT-GAP`, `VALD-RENDER`, `VALD-RESULT`, `VALD-PAGECOUNT`, `VALD-FAIL`, `VALD-APPROVE`, `VALD-FLAG`, `VALD-START`, `VALD-NO-STAGED-FILE`, `VALD-NO-SOURCE-RENDER`, `VALD-NO-DEST-RENDER`, `VALD-STAGED-RENDER-ERR`, `VALD-ERROR`, `VALD-AI-START`, `VALD-AI-VERDICT`, `VALD-AI-FAIL`, `PERM-READ`, `PERM-UNMATCHED`, `PERM-APPLY`, `CUT-DELTA`, `CUT-DELTA-EDIT`, `CUT-GATE-WAIVE`, `CUT-REPORT`, `SHIM-ENABLE`, `SHIM-HIT`, `SHIM-MISS`, `SEC-REDACT`, `SEC-CRED-CLEAR`

### Support Bundle & Compliance Reports (`DiagnosticsController`)
Download `GET /api/diagnostics/runs/{id}/support-bundle` to obtain a secret-redacted ZIP archive containing:
- `run.json`
- `reports.json`
- `audit-events.json`
- *(On any converted run — `CrystalFolder`, `CrystalUpload`, `WordUpload`, `PowerPointUpload`)*: `fidelity-findings.json`
- *(Crystal runs only)*: `crystal-preflight.json`

Staged `.rdl`/`.rpt`/`.docx`/`.pptx` files, rendered report output, and credentials are never included in support bundles. For formatted run sign-off reports, use `GET /api/diagnostics/runs/{id}/report-summary` (HTML print-ready default) or `GET /api/diagnostics/runs/{id}/report-pdf` (`txt` default, or `?format=html`).
