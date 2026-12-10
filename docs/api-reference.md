# Bold Reports Migrate — REST API Reference

Base URL: `http://localhost:5000` (local dev) or `http://localhost:8080` (Docker container; mapped to `8085` in `docker-compose.yml`).

## Authentication & CSRF Rules

1. **Optional Operator Token (`BoldReportsMigrate:ApiAccessToken`):** When configured, all `/api/*` requests must supply one of:
   - `Authorization: Bearer <token>`
   - `X-Api-Key: <token>`
   - `?access_token=<token>`
2. **Browser CSRF Protection (`SecurityMiddleware`):** Mutating `/api/*` requests (`POST`, `PUT`, `PATCH`, `DELETE`) from a browser (`Origin` or `Sec-Fetch-Site` header present) must include the `bm_csrf` cookie and matching `X-BoldMigrate-Csrf` header (handled automatically by `Api.request()` in `wwwroot/js/api.js`). Bold Reports viewer/designer internal endpoints (`/api/preview/*`, `/api/localreportviewer/*`, `/api/localreportdesigner/*`) are CSRF-exempt and rely on same-origin checks.

---

## Source Discovery & Preflight (`/api/sources`)

Implemented in `SourcesController.cs`:

| Method | Route | Description |
|---|---|---|
| `GET` | `/api/sources` | List supported source kinds (`SsrsRest`, `SsrsSoap`, `LocalRdlFolder`, `CrystalFolder`, `CrystalUpload`, `PowerPointUpload`, `WordUpload`), display metadata, and `SourceCapabilities` flags (`capabilities`, `canListFolders`, `canReadParameters`, `canReadPolicies`, `canListSubscriptions`, `canRenderSource`, `canReportModifiedUtc`). |
| `GET` | `/api/sources/preflight?sourceKind=CrystalFolder&folderPath=...` | Probe Crystal Reports runtime, worker bitness (`x64`/`x86`), `crpe32.dll` STA loadability, Bold Reports licensing, LocalDB, browser, `BoldDesignerHost.exe`, `RptToRdlAi.exe`, and optional `folderPath` (`AllowedLocalFolderRoots` & existence). Returns `CrystalPreflightReport` (`ready`, `isWindows`, `crystalRuntimeInstalled`, `crystalRuntimeBitness`, `crpe32Loadable`, `boldLicenseConfigured`, `boldLicenseSource`, `boldLicenseValid`, `localDbInstalled`, `browserInstalled`, `browserPath`, `workerAvailable`, `designerHostAvailable`, `aiAssistantAvailable`, `aiKeyConfigured`, `probes[]`). |
| `POST` | `/api/sources/preflight` | Same preflight check with JSON body `{ sourceKind, folderPath? }`. Unknown `sourceKind` returns `400 Bad Request`. |

---

## Migration Lifecycle (`/api/migration`)

Implemented in `MigrationController.cs`:

| Method | Route | Description |
|---|---|---|
| `POST` | `/api/migration/runs` | Create or return the active run. Body: `{ name?, sourceUrl?, forceNew?, sourceKind? }` where `sourceKind` is a `SourceKind` enum value (`SsrsRest`, `SsrsSoap`, `LocalRdlFolder`, `CrystalFolder`, `CrystalUpload`, `PowerPointUpload`, `WordUpload`). Setting `forceNew: true` abandons any prior active run first. |
| `GET` | `/api/migration/active-run` | Return the current active (non-`Abandoned`, non-`CutOver`) `MigrationRun`, or `null`/empty if none. |
| `GET` | `/api/migration/runs/{id}` | Get a specific `MigrationRun` by GUID. |
| `PUT` | `/api/migration/runs/{id}/credential-mode` | Switch credential vault mode (`InMemory` or `DpapiLocal`). `ExternalVault` returns `400`. |
| `POST` | `/api/migration/runs/{id}/connect` | Probe and connect source SSRS/PBIRS server (`Integrated`, `WindowsExplicit`, `Basic` over HTTPS). Body: `{ sourceUrl, username?, password?, authMode?, credentialMode? }`. |
| `POST` | `/api/migration/runs/{id}/connect-destination` | Authenticate to Bold Reports Server via `{ destinationUrl, email, password }` or `{ destinationUrl, bearerToken }`. |
| `POST` | `/api/migration/runs/{id}/fetch` | For SSRS runs, starts background discovery and staging (`202 Accepted`). For `LocalRdlFolder` runs, accepts optional `{ folderPath?, reportFolder?, dataSourceFolder?, dataSetFolder?, recursive? }` (validated via `LocalFolderGuard`), returning `200 OK` (`LocalFolderDiscoverResult`) synchronously when a folder path is supplied, `202 Accepted` when `run.SourceFolderPath` is already stored, or `400 Bad Request` if no folder path is available. |
| `POST` | `/api/migration/runs/{id}/local-folder/discover` | Unified 3-step `LocalRdlFolder` discovery: scans `.rdl` recursively plus optional or auto-detected sibling `.rsds`/`.rds` and `.rsd` folders (`{ reportFolder, folderPath?, dataSourceFolder?, dataSetFolder?, recursive? }`), stages files, and runs `TransformEngine` into Step 2. |
| `POST` | `/api/migration/runs/{id}/local-folder/upload` | Multipart upload for browser-picked local folders (`files`, `relativePaths[]`, `sourceLabel?`, up to 500 `.rdl`/`.rsds`/`.rds`/`.rsd` files, 50 MB/file, 400 MB/batch). Enforces `UploadPathValidator` & XXE-safe XML checks and stages directly into Step 2. |
| `GET` | `/api/migration/local-folder/browse` | Directory browser for Step 1 `Local .RDL Folder` (`?path=`), returning immediate non-hidden subdirectories constrained by `LocalFolderGuard` and `AllowedLocalFolderRoots`. |
| `POST` | `/api/migration/runs/{id}/check` | Start background `TransformEngine` rewrite and classification (`202 Accepted`). |
| `GET` | `/api/migration/runs/{id}/poll` | Poll run progress, item counts, validation counts, compatibility bucket totals, plus Crystal conversion state (`sourceKind`, `sourceFolderPath`, `conversionPhaseSummary`, `reportsConverting`, `reportsConverted`, `fidelityTotals: { mapped, approximated, noEquivalent, unmapped, notApplicable }`). |
| `GET` | `/api/migration/runs/{id}/log` | Return in-memory live log entries (`LiveLogEntry[]`) for the run. |
| `POST` | `/api/migration/runs/{id}/abandon` | Abandon the run, delete staging + `_designer-cache`, and clear credentials. |

---

## Crystal Reports, Word & PowerPoint Intake, Conversion, Fidelity & Exports (`/api/migration`)

Implemented in `MigrationController.cs`:

| Method | Route | Description |
|---|---|---|
| `POST` | `/api/migration/runs/{id}/crystal/credentials` | Store write-only Crystal secrets in `ICredentialStore` (never SQLite/logs). Body: `{ licenseKey?, isOfflineKey?, databaseLogonsJson?, anthropicApiKey?, clearAnthropicKey?, clearDatabaseLogons? }`. Returns `{ success, hasLicenseKey, isOfflineKey, hasDatabaseLogons, hasAnthropicKey, licenseSource }` (`"vault"`, `"environment"`, or `"none"`). |
| `GET` | `/api/migration/runs/{id}/crystal/credentials/status` | Return boolean vault/env presence status (`hasLicenseKey`, `isOfflineKey`, `hasDatabaseLogons`, `hasAnthropicKey`, `licenseSource`). Never echoes raw secrets. |
| `POST` | `/api/migration/runs/{id}/crystal/discover-folder` | Scan a local folder (via `LocalFolderGuard` + `CrystalOleValidator`) for valid `.rpt` files. Body: `{ folderPath, recursive?, dataFolders? }`. Returns `{ success, runId, discoveredCount, validRptCount, invalidFiles }`. |
| `POST` | `/api/migration/runs/{id}/crystal/upload` | Multipart form upload (`files`) of `.rpt` files (max 50 MB per file, 200 MB per batch; limit `210_000_000` bytes). Validates filenames (`UploadPathValidator`) and CFBF headers (`CrystalOleValidator`). Returns `{ success, runId, uploadedCount, rejectedFiles }`. |
| `POST` | `/api/migration/runs/{id}/crystal/convert` | Start out-of-process 8-phase conversion (`202 Accepted`, `{ status: "Converting", runId }`). Optional body: `{ reportIds?, designerMode?, keepEvidence?, aiEnabled?, dataFolders?, markerStyle?, repairExpressions?, evidence? }`. `evidence` is `full` \| `essential` \| `none`; sending `{ reportIds, evidence: "full" }` over already-converted reports is how a report is proved after a fast first pass. |
| `GET` | `/api/migration/runs/{id}/crystal/proof-selection` | The default proving selection: every converted report with `FidelityUnmapped > 0`, `FidelityNoEquivalent > 0`, `ExpressionRate < 100` or `DesignRate < 100`, **plus a random 5% control sample of the clean ones**, seeded from the run id so a reload does not reshuffle it. Returns `{ runId, convertedCount, flaggedCount, controlCount, cleanCount, reportIds, reports: [{ reportId, name, reason, control }] }`. |
| `POST` | `/api/migration/runs/{id}/office/upload?sourceKind={WordUpload\|PowerPointUpload}` | Multipart form upload (`files`) of Office documents — `.docx`/`.doc`/`.docm`/`.rtf` for `WordUpload`, `.pptx`/`.ppt`/`.pptm` for `PowerPointUpload` (max 100 MB per file, 400 MB per batch; request limit `420_000_000` bytes). Validates filenames (`UploadPathValidator`) and container signatures (`OfficeDocumentValidator`). Returns `{ success, runId, sourceKind, uploadedCount, rejectedFiles }`; `400` with `{ message, rejectedFiles }` when nothing was accepted, and `400` when `sourceKind` is missing or not an Office kind. |
| `POST` | `/api/migration/runs/{id}/office/convert` | Start out-of-process Word / PowerPoint conversion (`202 Accepted`, `{ status: "Converting", runId }`). Optional body: `{ reportIds? }`. Returns `400` when the run is not a `WordUpload` / `PowerPointUpload` run. |
| `GET` | `/api/migration/runs/{id}/fidelity` | Run-wide construct fidelity rollup (populated for Crystal, Word and PowerPoint runs): `{ runId, totals: { mapped, approximated, noEquivalent, unmapped, notApplicable }, findingsCount, constructs: [{ construct, status, count, reportCount, sampleDetail, articleUrl }] }`. |
| `GET` | `/api/migration/runs/{id}/reports/{reportId}/fidelity` | Report-level ledger details: `{ runId, reportId, name, conversionOutcome, conversionVerdict, conversionRate, counts, findings: [{ id, path, construct, status, detail, articleUrl, sourceExcerpt }] }`. |
| `GET` | `/api/migration/runs/{id}/reports/{reportId}/crystal-artifacts` | List persisted conversion artifacts (`id`, `kind`, `relativePath`, `sizeBytes`, `createdUtc`, `url`) plus parsed JSON arrays `designChecks` (`DesignChecksCsv`) and `expressions` (`ExpressionsCsv`). |
| `GET` | `/api/migration/runs/{id}/reports/{reportId}/crystal-artifacts/{kind}` | Download an artifact file (by `Kind` such as `CrystalDesignPng`, `CrystalPreviewPng`, `BoldPreviewPng`, `BoldDesignerPng`, `BoldViewerPng`, `RdlDesignPng`, `DesignDiffPng`, `PreviewDiffPng`, `DesignCrystalItemsPng`, `DesignRdlItemsPng`, `DesignChecksCsv`, `ExpressionsCsv`, `MappingCsv`, `MappingSummaryTxt`, `ReportHtml`, `CrystalPreviewPdf`, `BoldPreviewPdf`, `ExtractionXml`, `AiAssessmentJson`, or by filename). Enforces staging containment and traversal checks. |
| `GET` | `/api/migration/runs/{id}/exports/{name}` | Generate and download converted-run exports via `CrystalExportService` (shared by Crystal, Word and PowerPoint runs). Supported `{name}` values: `fidelity.csv`, `summary.csv`, `summary.html`, `inventory.csv`, `item-results.json`, `converted-rdl.zip`. `summary.html` is titled after the run's own `SourceKind`. |
| `POST` | `/api/migration/runs/{id}/reclassify` | Re-run compatibility classification (`TransformEngine`) across staged reports in the run. Returns `{ success: true, runId, reclassifiedCount }`. |

---

## Catalog, Data Sources & Dependencies

| Method | Route | Description |
|---|---|---|
| `GET` | `/api/migration/runs/{id}/estate?skip=0&take=100` | Paginated catalog items (`take` clamped `1..1000`) and type summary counts. |
| `GET` | `/api/migration/runs/{id}/datasources` | List staged shared data sources with redacted connection strings and credential status. |
| `PUT` | `/api/migration/runs/{id}/datasources/{dataSourceId}/credentials` | Save credential retrieval mode, optional credentials, and connection string to vault and `.rsds` XML. |
| `POST` | `/api/migration/runs/{id}/datasources/{dataSourceId}/validate-and-save` | Test SQL Server connectivity live (with optional `trustServerCertificate`) and persist on success. Returns `certUntrusted: true` on untrusted TLS errors. |
| `POST` | `/api/migration/runs/{id}/datasources/bulk-remap` | Preview (`dryRun: true`) or apply host, database, raw string, credential mode, username/password, and TLS trust updates across staged `.rsds` files. Both `before` and `after` connection strings in the response are redacted with `Redactor.RedactConnectionString`. |
| `GET` | `/api/migration/runs/{id}/embedded-datasources` | List every report-level ("embedded") connection across the run's staged RDLs — `reportId`, `reportName`, `dataSourceName`, `provider`, redacted `connectString`, best-effort `server` / `database`, `integratedSecurity`, `hasCredentials`, `credentialRetrieval`, `userName`. Crystal-converted reports have only these. |
| `PUT` | `/api/migration/runs/{id}/reports/{reportId}/embedded-datasources/credentials` | Store or clear the account one embedded connection should use. Body: `{ dataSourceName, userName, password, credentialRetrieval }`. An empty `password` on an edit keeps the stored one. The password goes to the vault only; the RDL is never rewritten. |
| `POST` | `/api/migration/runs/{id}/embedded-datasources/remap` | Preview (`dryRun: true`) or apply server / database / raw-string rewrites inside embedded connection strings, in the **staged** RDLs only. Body: `{ reportIds, dataSourceNames, findServer, replaceServer, findDatabase, replaceDatabase, rawFind, rawReplace, dryRun }`. Change rows are redacted on both sides. |
| `GET` | `/api/migration/runs/{id}/reports` | List all reports with state, bucket, `blockReason`, `featureTags`, `parameterCount`, `uploadAttempts`, plus Crystal fields (`sourceFormat`, `conversionOutcome`, `conversionVerdict`, `conversionRate`, `mappingRate`, `expressionRate`, `designRate`, `previewRate`, `conversionSummary`, `fidelity: { mapped, approximated, noEquivalent, unmapped, notApplicable }`). |
| `POST` | `/api/migration/runs/{id}/select-reports` | Persist selected report IDs (`{ selectedReportIds: Guid[] }`); unselected non-blocked reports become `Excluded`. |
| `GET` | `/api/migration/runs/{id}/dependencies/verify` | Verify all `DataSourceReference`, `SharedDataSetReference` (including chained DS), and `Subreport` links plus cycle detection (`DependencyVerificationSummary`). |
| `POST` | `/api/migration/runs/{id}/reports/{reportId}/rebind-reference` | Rewrite a broken `DataSource`, `DataSet`, or `Subreport` reference in staged RDL XML. Body: `{ referenceType, oldReference, newReference }`. |
| `GET` | `/api/migration/runs/{id}/permissions` | List discovered SSRS `PermissionMapping` records. |
| `GET` | `/api/migration/runs/{id}/subscriptions` | List discovered SSRS `SubscriptionRecord` inventory. |

---

## Validation, Visual Comparison, Preview & Review

| Method | Route | Description |
|---|---|---|
| `POST` | `/api/migration/runs/{id}/validate` | Start background `ValidationEngine` CSV/PDF comparison against live SSRS (`202 Accepted`). |
| `POST` | `/api/migration/runs/{id}/validate-render?concurrency=5` | Start background headless Playwright render validation (`RenderValidationEngine`) for all or `{ reportIds }` (`202 Accepted`). |
| `POST` | `/api/migration/runs/{id}/skip-validation` | Mark non-blocked reports `AutoPassed` (`Skipped`) to allow immediate upload. |
| `GET` | `/api/migration/runs/{id}/validation-summary` | Return card/table summary counts (`passed`, `dataSourceOffline`, `failed`, `needsManualCheck`, `skipped`) and `ValidationSummaryCardDto[]` including `crystalArtifactsAvailable`, `crystalDesignThumbUrl`, `crystalPreviewThumbUrl`, `boldPreviewThumbUrl`, `conversionVerdict`, `conversionRate` (`screenshotUrl` falls back to `boldPreviewUrl ?? boldDesignerUrl` when Playwright screenshot absent). |
| `DELETE` | `/api/migration/runs/{id}/validation-results` | Clear stored `ValidationResults` and cached PNG screenshots, resetting validated states to `Analysed`. |
| `GET` | `/api/migration/runs/{id}/reports/{reportId}/validation` | Return latest measured `ValidationResult` or `{ validated: false }`. |
| `GET` | `/api/migration/runs/{id}/reports/{reportId}/rdl` | Return `originalRdl` (`__originals/`) and `transformedRdl` (staged) XML for diff inspection. |
| `GET` | `/api/migration/runs/{id}/screenshots/{reportId}.png` | Serve captured Playwright local preview PNG. |
| `GET` | `/api/migration/runs/{id}/screenshots/{reportId}/source.png?refresh=false` | Serve SSRS `IMAGE` (PNG) render for SSRS runs, or serve the report's `CrystalPreviewPng` (falling back to `CrystalDesignPng`) artifact for `CrystalFolder` / `CrystalUpload` runs. |
| `GET` | `/api/migration/runs/{id}/screenshots/{reportId}/visual-diff.png` | Serve the deterministic ink-aligned diff written by `InkImageComparer` (red = ink only in the source, blue = ink only in Bold Reports, grey = ink in both). |
| `GET` | `/api/migration/runs/{id}/reports/{reportId}/ai-visual-verdict?pairId=` | Return the cached AI visual verdict for SSRS or Crystal render pairs, or `{ available: false, configured, hasImages, reason }` (optional `pairId`: `crystal-preview`, `bold-designer`, `crystal-design`, or `playwright`). Never calls a provider. |
| `POST` | `/api/migration/runs/{id}/reports/{reportId}/ai-visual-verdict` | Judge a source/Crystal vs Bold Reports render pair now (body `{ refresh, pairId? }`). Requires both renders to exist (`screenshots/` or Crystal preview/design PNG artifacts); Word/PowerPoint without a source render return `{ available: false }`. Returns `verdict`, `confidence`, `similarityScore`, `layoutOnly`, `summary`, `recommendedAction`, `differences[]`, `layoutSimilarity`, `contentSimilarity` (0–100), data inventory (`sourceDataPoints`, `matchedDataPoints`, `dataComplete`, `missingData[]`), deterministic score, provider / model / token counts, and `instructions[]`. `AI-001` when no key is configured. A failure here never changes the report's own validation result. |
| `GET` | `/api/migration/runs/{id}/crystal/ai-recover` | Crystal runs only (`CrystalFolder` / `CrystalUpload`). Returns `{ applicable, configured, provider, model, errorCode, reason, running, recoverable[], failedCount, missedCount, cleanCount }` listing failed (`Blocked` / `Failed`) or partial/missed (`NeedsReview` / `< 100%` / unmapped / no-equivalent) Crystal reports eligible for AI recovery using the active provider in Settings -> AI (`Anthropic`, `OpenAI`, `Gemini`, `Azure OpenAI`). Never calls a provider. |
| `POST` | `/api/migration/runs/{id}/crystal/ai-recover` | Crystal runs only. Optional body `{ reportIds?: Guid[] }` (omitted targets all recoverable failed/missed `.rpt` reports). Queues background Crystal re-conversion (`202 Accepted`, `{ success: true, status: "Converting", runId, targetedCount, provider, model }`) with `AiEnabled = true` via `CrystalWorkerEnvHelper` (no Designer PNGs sent). Returns `400` if no AI provider key is configured or run is not Crystal, `409` if already converting. |
| `GET` | `/api/migration/runs/{id}/reports/{reportId}/ai-fix` | Returns unified AI Auto-Fix & Repair status across **all** source kinds (`provider`, `model`, `strictMasking`, `maskScreenshots`, `autoFixEnabled`, `autoApplySafeFixes`, `maxAttempts`, `requiredParameters[]`, `plan`, `escalationAvailable`, `smtpConfigured`). Never calls an AI provider. |
| `POST` | `/api/migration/runs/{id}/reports/{reportId}/ai-fix` | Runs on-demand privacy-masked AI RDL diagnosis, layout optimization, expression repair, and gated query/field repair with a self-healing verification loop (`<= 3` attempts via `BoldRdlVerificationGate`). Safe verified fixes can auto-apply when opted in; query/field edits always hold in `Ready` state for explicit Accept; exhausting 3 attempts writes a sanitized `AiEscalationRecord`. |
| `GET` | `/api/migration/runs/{id}/reports/{reportId}/ai-fix/candidate-rdl` | Returns `{ hasCandidate, stagedRdl, candidateRdl }` for inspecting diffs before Accept. |
| `POST` | `/api/migration/runs/{id}/reports/{reportId}/ai-fix/accept` | Replaces the staged RDL with the verified candidate (retaining `.original.rdl`), marking the report locally updated for publish. |
| `POST` | `/api/migration/runs/{id}/reports/{reportId}/ai-fix/revert` | Restores `.original.rdl` over the staged RDL cleanly. |
| `GET` | `/api/migration/runs/{id}/ai-auto-fix` | Returns run-level AI Auto-Fix eligibility (`eligible[]`), `queryPending[]` requiring explicit operator approval, and `escalated[]` reports needing 1-click Support escalation. |
| `POST` | `/api/migration/runs/{id}/ai-auto-fix` | Starts opt-in bulk AI Auto-Fix & Verify (`202 Accepted`, or `409` if already running) for selected reports below Full / with errors (`allowQueryEdits`, `autoApplySafeFixes`, `includeVisuals`). |
| `POST` | `/api/migration/runs/{id}/reports/{reportId}/ai-layout-audit` | Renders the report locally with deterministic Zero-PII synthetic sample rows (`StagedSampleDataBuilder`) and runs a single-image Bold Reports layout-only audit without real data or credentials. |
| `POST` | `/api/migration/runs/{id}/reports/{reportId}/ai-escalate` | Confirms 1-click Support escalation (`method`: `smtp` \| `mailclient` \| `download`) after 3 failed verification attempts, bundling issue summary, runtime errors, full 3-attempt Q&A transcript (`ai-escalation-transcript.md`, `ai-attempts.json`), and credential-masked RDLs. |
| `GET` | `/api/migration/runs/{id}/reports/{reportId}/data-diff` | Export CSV from source SSRS and `StagedReportRenderer`, run `DataDiffEngine.Compare`, and return row/cell comparison (`available`, `verdict`, `summary`, `isLayoutOnlyDifference`, `sourceColumns`, `targetColumns`, `sourceRowCount`, `targetRowCount`, `cellDifferences`, `onlyInSource`, `onlyInTarget`, `truncated`). Returns `404` for runs without `SourceServerUrl`. |
| `GET` | `/api/migration/runs/{id}/preview/reports` | List staged reports and resolved dependencies with local viewer/designer service URLs. |
| `GET` | `/api/migration/runs/{id}/designer-config` | Return Bold Reports server designer URLs and `hasAuthorizationToken` (never echoes JWT). |
| `POST` | `/api/migration/runs/{id}/embed-config` | CSRF-protected POST releasing same-origin embedded Viewer/Designer URLs (`origin`, `tenantId`, `reportServerUrl`, `viewerServiceUrl`, `designerServiceUrl`, `serviceAuthorizationToken`) for the destination Bold Reports Server. |
| `GET` | `/api/migration/runs/{id}/review-queue` | List reports in `AwaitingReview` state. |
| `POST` | `/api/migration/runs/{id}/reports/{reportId}/approve` | Approve report and record `Approval` audit entry. |
| `POST` | `/api/migration/runs/{id}/reports/{reportId}/flag` | Flag report (`ReportState.Flagged`) for designer editing. |
| `POST` | `/api/migration/runs/{id}/reports/bulk-approve?minAccuracy=99.0` | Sequentially approve `AwaitingReview` reports until first report below `minAccuracy`. |

---

## Upload, Destination Management & Cutover

| Method | Route | Description |
|---|---|---|
| `POST` | `/api/migration/runs/{id}/upload/dry-run?conflictPolicy=Skip` | Scan destination items and return an `UploadDryRunPlan` (`Create`, `Skip`, `Overwrite`, `Rename`, `Blocked`). |
| `POST` | `/api/migration/runs/{id}/upload?action=&conflictPolicy=` | Start 4-stage upload (`202 Accepted`), or pass `action=pause` / `action=resume` (`200 OK`). |
| `GET` | `/api/migration/runs/{id}/upload/outcome` | Return persisted upload outcome breakdown (`total`, `uploadedCount`, `notUploadedCount`, `uploaded[]`, `notUploaded[]` with `state`, `reason`, `fix`). |
| `POST` | `/api/migration/runs/{id}/retry` | Re-queue `UploadFailed` reports and re-run upload (`202 Accepted`). |
| `GET` | `/api/migration/runs/{id}/destination/sections` | Group run reports by folder and compare with live Bold Reports items. |
| `POST` | `/api/migration/runs/{id}/destination/delete-reports` | Delete run reports (`reportIds`, `sections`, or `deleteAll`, plus optional `deleteCategories`) from Bold Reports and reset local state to `Analysed`. |
| `POST` | `/api/migration/runs/{id}/delta-sync` | Run incremental `DeltaSyncEngine` check against SSRS. |
| `GET` | `/api/migration/runs/{id}/cutover` | Evaluate 5 blocking gates + 1 advisory shim gate (`{ ready, gates, gateCount, advisoryGates }`). |
| `POST` | `/api/migration/runs/{id}/cutover` | Finalize cutover (`RunStatus.CutOver`), clean up staging, and clear credentials. Requires at least 1 uploaded report. |

---

## Local Preview Viewer & Designer (`/api/preview/runs/{runId}`)

- **Viewer (`LocalReportViewerController`):**
  - `POST /api/preview/runs/{runId}/viewer/PostReportAction`
  - `POST /api/preview/runs/{runId}/viewer/PostFormReportAction`
  - `GET /api/preview/runs/{runId}/viewer/GetResource`
  - `GET /api/preview/runs/{runId}/viewer/render-logs?reportPath=...`
- **Sample data (preview only — the staged report keeps the data source it was converted with):**
  - `POST /api/preview/runs/{runId}/viewer-sample/PostReportAction` and the matching `PostFormReportAction` / `GetResource`, which render the report against deterministic in-memory rows instead of opening a database socket.
  - `GET /api/migration/runs/{id}/sample-data-options` and `PUT …` — `{ rowsPerDataset, randomSeed }`, held in memory for the run (`1..200` rows).
  - `GET /api/migration/runs/{id}/reports/{reportId}/sample-data.json` and `…/sample-data.csv?rows=&seed=` — the same generated rows as a file, so the rows can be loaded into the customer's own database.
- **Designer (`LocalReportDesignerController`):**
  - `POST /api/preview/runs/{runId}/designer/PostDesignerAction`
  - `POST /api/preview/runs/{runId}/designer/PostFormDesignerAction`
  - `POST /api/preview/runs/{runId}/designer/UploadReportAction`
  - `POST /api/preview/runs/{runId}/designer/PostReportAction`
  - `POST /api/preview/runs/{runId}/designer/PostFormReportAction`
  - `GET /api/preview/runs/{runId}/designer/GetResource`
  - `GET /api/preview/runs/{runId}/designer/GetImage`

---

## Standalone Tools, Settings, Diagnostics & Operations

| Method | Route | Description |
|---|---|---|
| `POST` | `/api/migration/local-folder` | Execute local folder migration (`LocalFolderMigrationRequest`). |
| `GET` | `/api/migration/local-folder/logs` | Stream current logs from `LocalFolderMigrationService`. |
| `POST` | `/api/migration/expression/evaluate` | Analyze and mock-evaluate an SSRS expression (`ExpressionTestRequest`). |
| `GET` | `/api/migration/expression/samples` | Return sample SSRS expressions. |
| `POST` | `/api/tools/bold-delete/list` | Connect per-request (`{ url, email, password }`, validated by `OutboundUrlGuard.Check` with redacted errors) and list `Report`, `Dataset`, `Datasource`, and `Folder` items. |
| `POST` | `/api/tools/bold-delete/delete` | Delete selected `items: [{ id, itemType }]` (or legacy `reportIds`) in dependency order (`Report -> Dataset -> Datasource -> Folder`). |
| `GET` | `/api/migration/ai/providers` | List the bring-your-own-key vision providers (`id`, `name`, `defaultModel`, `hasKey`, `requiresEndpoint`). Never returns a key. |
| `POST` | `/api/migration/ai/credentials` | Store or clear one provider's key, and for Azure OpenAI its endpoint and deployment. Keys go to `ICredentialStore` only — never SQLite, `settings.json` or a log. The Azure endpoint passes `OutboundUrlGuard.Check` at save time and again before every call. |
| `POST` | `/api/migration/ai/detect-local-key` | Re-scan this machine for an Anthropic key a Claude installation already holds — `ANTHROPIC_API_KEY`, or `env.ANTHROPIC_API_KEY` / `apiKeyHelper` in the operator's own `~/.claude/settings.json`. Returns where a key was found, never the key. The Claude sign-in token in `~/.claude/.credentials.json` is **not** read: it authenticates a Claude.ai subscription, not the Anthropic API. |
| `POST` | `/api/migration/ai/test-key` | A short text-only probe that validates the key **and** that the named model accepts images, so a wrong model id fails at configuration time rather than at review time. Returns `{ success, model, message }`, message redacted. |
| `POST` | `/api/scanner/analyse` | Multipart upload (`.rdl`, `.rdlc`, `.xml`, max 25 MB) for server-side `TransformEngine` compatibility analysis. Returns `{ fileName, sizeBytes, schemaVersion, bucket, blockReasonCode, message, actions, featureTags, parameterCount, dataSourceNames, sharedDataSetReferences, warnings }` (`warnings[]` contains `{ code, bucket, message, article }`). |
| `GET` | `/api/settings` | Return current `MigrationSettings` (dotted JSON keys for core engine, validation, staging, URL shim, and `Conversion.*` defaults). |
| `PUT` | `/api/settings` | Validate, normalize, apply, and persist mutable settings to `settings.json` (rejects invalid `UrlShim.ListenPath` with `400`). |
| `GET` | `/api/settings/rules` | Return active compatibility rules (`version`, `rules`) from `CompatibilityRulesLoader`. |
| `GET` | `/api/diagnostics/runs/{id}/support-bundle` | Download redacted ZIP archive (`run.json`, `reports.json`, `audit-events.json`, plus `fidelity-findings.json` on every converted run — `CrystalFolder`, `CrystalUpload`, `WordUpload`, `PowerPointUpload` — and `crystal-preflight.json` when `SourceKind` is `CrystalFolder` or `CrystalUpload`). |
| `GET` | `/api/diagnostics/runs/{id}/report-pdf` | Download plain-text audit sign-off summary (`migration-report-{id}.txt`) by default (`?format=txt`), or pass `?format=html` for the formatted print-ready HTML summary report (`text/html`). Returns `400` on invalid `format`. |
| `GET` | `/api/diagnostics/runs/{id}/report-summary` | Serve the formatted print-ready HTML summary report (`text/html`) with KPI tiles, estate table, redacted URLs, and `@media print` CSS (`?format=html` default, or `?format=txt`). Returns `400` on invalid `format`. |
| `GET` | `/health` | ASP.NET Core health check (`Healthy` or `Degraded`). |
| `GET` | `/ReportServer?...` / `/Reports/Pages/Report.aspx?ItemPath=...` | `UrlShimMiddleware` redirector (when `UrlShim.Enabled` is `true`). Resolves source paths via a single indexed SQLite query (`FindUrlMappingBySourcePathAsync` / `IX_UrlMappings_SourcePath`). |

### Mutable `Conversion.*` Keys in `GET / PUT /api/settings`

| JSON Key | Default | Bounds / Normalization |
|---|---|---|
| `Conversion.KeepEvidence` | `true` | Retain `report.html`, snapshots, CSV ledgers, extraction XML |
| `Conversion.MaxParallel` | `0` (auto) | `0` resolves automatically (from memory, CPU and evidence tier for Crystal; `Math.Clamp(ProcessorCount / 2, 2..8)` for Office workers); explicit values are clamped `1..16` for both Crystal and Office |
| `Conversion.TimeoutSeconds` | `600` | Clamped `60..3600` per report/document — governs both Crystal and Office (Word & PowerPoint) workers |
| `Conversion.DesignerMode` | `"auto"` | `"auto"`, `"host"`, `"desktop"`, `"none"` (`"online"` excluded) |
| `Conversion.DesignerSeconds` | `90` | Clamped `15..600` |
| `Conversion.ComparePreview` | `"auto"` | `"auto"`, `"true"`, `"false"` (`"always"` -> `"true"`, `"never"` -> `"false"`) |
| `Conversion.PreviewPages` | `2` | Clamped `1..20` |
| `Conversion.DesignImageMatch` | `0.96` | Clamped `0.50..1.00` |
| `Conversion.PreviewMatch` | `0.75` | Clamped `0.10..1.00` |
| `Conversion.PreviewRadius` | `4` | Clamped `0..12` |
| `Conversion.AcceptRate` | `95` | Clamped `50..100` |
| `Conversion.DesignTarget` | `98` | Clamped `50..100` |
| `Conversion.ExpressionLoops` | `5` | Clamped `0..10` |
| `Conversion.MarkerStyle` | `"Visible"` | `"Visible"`, `"Annotation"`, `"None"` |
| `Conversion.RepairExpressions` | `true` | Enable Phase 5 expression repair loop |
| `Conversion.AiEnabled` | `false` | Opt-in Anthropic AI repair |
| `Conversion.AiModel` | `"claude-opus-5-5"` | Claude model identifier |
| `Conversion.AiAttempts` | `3` | `0` maps to `3`; otherwise clamped `1..10`. Previously `0` meant unlimited, which had no upper bound on wall clock |
| `Conversion.AiStall` | `3` | Clamped `1..10` |
| `Conversion.AiImages` | `true` | Include page-1 snapshots in AI context |
| `Conversion.DataFolders` | `null` | Optional `;`-delimited sample/CSV folders |
| `Conversion.Evidence` | `"full"` | `"full"` \| `"essential"` \| `"none"`. A dropped measurement is recorded as **absent** (`DesignImageScore = -1`), never as a zero |
| `Conversion.PerReportBudgetMb` | `1600` | Clamped `256..8192`. Divides available memory to decide auto parallelism |
| `Conversion.ExpressionBisectBudget` | `20` | `0` means no limit; otherwise clamped `4..200` renders per bisection |
| `Conversion.AiBudgetSeconds` | `900` | Clamped `60..3600`. Stops the repair loop cleanly and keeps its best attempt |

### `Ai.*` Keys (on-demand visual review)

| JSON Key | Default | Bounds / Normalization |
|---|---|---|
| `Ai.Visual.Provider` | `"anthropic"` | `anthropic`, `openai`, `azure-openai`, `gemini` |
| `Ai.Visual.Model` | `""` | Empty means the provider's shipped default (`claude-sonnet-5-5` for Anthropic, `gpt-4o` for OpenAI, `gemini-3.8-flash` for Google Gemini, deployment-defined for Azure OpenAI) |
| `Ai.Visual.Endpoint` | `""` | Azure OpenAI only. The one operator-supplied host; https required, `OutboundUrlGuard.Check` at save and before every call |
| `Ai.Visual.Deployment` | `""` | Azure OpenAI only, and mandatory there — Azure treats the deployment name as the model |
| `Ai.Visual.TimeoutSeconds` | `90` | Clamped `10..600` |
| `Ai.Visual.MaxPerRun` | `25` | Clamped `1..500`. A runaway guard on on-demand calls |
| `Ai.MaxImageEdge` | `1568` | Clamped `256..4096`. Longest edge a render is downscaled to before it is sent |
| `Ai.AllowLocalClaudeKey` | `true` | Use an Anthropic key this machine already holds (`ANTHROPIC_API_KEY`, or `env.ANTHROPIC_API_KEY` in `~/.claude/settings.json`) instead of asking for one. A key saved in the vault always wins |
| `Ai.AllowLocalClaudeHelper` | `true` | Whether the `apiKeyHelper` command named in `~/.claude/settings.json` may be run to obtain that key. Separate because this one executes a command. Ignored when `Ai.AllowLocalClaudeKey` is `false` |
| `Ai.Privacy.StrictMasking` | `true` | Reversible pseudonymization (`__FLD_##__`, `__PRM_##__`, `__SQLSTR_##__`, `__LIT_##__`) plus stripped DB hosts, databases, paths, emails, IPs, and withheld `<DataSources>` |
| `Ai.Privacy.MaskScreenshots` | `false` | Never send real data screenshots to external AI providers; force Zero-PII synthetic sample renders for layout audits |
| `Ai.AutoFix.Enabled` | `false` | Opt-in flag enabling the bulk AI Auto-Fix & Verify panel in Step 2 across all source kinds |
| `Ai.AutoFix.AutoApplySafeFixes` | `true` | Auto-apply verified layout & expression fixes to staging (keeps `.original.rdl` for Revert); Query/Field edits always pause for operator Accept |
| `Ai.AutoFix.MaxAttempts` | `3` | Clamped `1..3`. Max self-healing verification attempts before preparing a 1-click Support escalation package |
