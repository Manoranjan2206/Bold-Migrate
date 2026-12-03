# Bold Reports Migrate — Unified Multi-Source Migration Platform

**Specification for Crystal Reports, PowerPoint and Word migration on the Bold Reports Migrate engine**

| | |
|---|---|
| Status | Partially Implemented — Crystal `.rpt` end-to-end conversion, 8-phase proving, worker protocol, fidelity ledger, preflight, and UI integrated under `src/` and `tests/` ([ADR-004](decisions/004-crystal-out-of-process-worker.md)); `converters/rpt-to-rdl/` removed. Phase 0 durable `WorkItems` lease queue / Roslyn CI gates / Prometheus `/metrics` and Phases 4–5 (`ppt-to-rdl`, `word-to-rdl`, installer) remain deferred. |
| Version | 0.1 (2026-12-01) |
| Supersedes | `converters/rpt-to-rdl/docs/AI-Assisted-Migration-Workflow.md` (stale — see §2.4) |
| Related | `docs/application-spec.md`, `docs/api-reference.md`, `docs/decisions/` |
| Audience | Engineering, QA, Support, Documentation, Product |

---

## 0. The one sentence

Bold Reports Migrate becomes a **single durable migration engine with pluggable sources**, in which Crystal Reports, PowerPoint and Word are first-class source kinds alongside SSRS/PBIRS; every unit of work is a persisted, leased, idempotent, resumable job; every conversion decision is recorded in a fidelity ledger that is published to the customer; and nothing is ever silently dropped.

Four product promises drive every decision below. They are stated as testable invariants, not aspirations.

| # | Promise | Invariant | Enforced by |
|---|---|---|---|
| **P1** | **Never lose work** | No stage may hold completed work only in memory. Every item transition is committed before the next item starts. | `WorkItem` table + incremental flush + CI gate `no-deferred-flush` (§12.3) |
| **P2** | **Log everything** | Every state change, external call, conversion decision and failure carries a run id, item id, correlation id and a **catalogued** event code, and lands in a durable per-run log. | `MigrationLogger` v2 + CI gate `event-codes-catalogued` (§12.3) |
| **P3** | **Resume, never restart** | After any interruption — crash, kill, power loss, deploy — a run resumes at the first incomplete work item. Completed work is never repeated and never duplicated at the destination. | Lease-based `WorkItem` queue + two-phase upload intent (§5) |
| **P4** | **Tell the truth** | A construct the tool cannot convert produces a ledger finding, a visible marker in the output, and a line in the published limitations document. A silent drop is a **defect**, not a limitation. | `FidelityFinding` + CI gate `no-silent-drop` (§7) |

---

## 1. Goals and non-goals

### 1.1 Goals

1. **One engine, many sources.** `.rdl` (SSRS REST/SOAP, local folder), `.rpt` (Crystal), `.pptx`, `.docx` all enter the same discover → convert → transform → verify → validate → upload → cutover pipeline, with the same persistence, logging, state machine, retry and audit.
2. **Durable, resumable execution.** A 5,000-report estate interrupted at item 4,900 resumes at 4,901. Interruption during discovery, conversion, validation or upload is equally recoverable.
3. **Zero destination duplicates on retry.** Crash-retry after a partially-successful upload must reconcile, not re-create.
4. **Auditable fidelity.** For every report, the operator and the customer can see exactly which source constructs were mapped, approximated, had no equivalent, or were not handled — each with an article link.
5. **Customer-shippable.** Installable, licensable, offline-capable, preflight-checked, supportable from a single bundle, documented, and safe by default on a customer network.
6. **A harness that is enforced, not described.** Engineering rules are CI gates with evidence artifacts, not prose.

### 1.2 Non-goals for this specification

- **Replacing the Crystal conversion engine.** `converters/rpt-to-rdl/src/` is kept and wrapped (§4). Its mapping *quality* is raised by the separate fidelity programme in §13, not by this integration.
- **An AI-assisted repair loop.** `converters/rpt-to-rdl/tools/AiAssistant` stays out of the shipped product until the data-handling decision in §15 R1 is resolved by Product and Legal.
- **Multi-tenant SaaS hosting.** The product remains a single-operator, on-premises desktop or container application.
- **Crystal schedules, Business Views, or Repository objects.**
- **Bidirectional sync.** Migration is one-way; Delta Sync re-pulls and never writes to the source.

### 1.3 Terminology

| Term | Meaning |
|---|---|
| **Source kind** | Where definitions come from *and in what format* (`SsrsRest`, `CrystalFolder`, …). Replaces the protocol-only `SourceApi`. |
| **Work item** | The durable unit of execution: one (run, stage, catalog item) triple with its own status, attempt count and lease. |
| **Stage** | `Discover`, `Convert`, `Transform`, `Verify`, `Validate`, `Upload`, `Cutover`. |
| **Fidelity finding** | One recorded decision about one source construct. The atom of the ledger. |
| **Conversion worker** | The out-of-process executable that performs a source-specific conversion under a different runtime (§4). |

---

## 2. Current state — the honest baseline

This plan depends on this section being accurate. Every claim is cited.

### 2.1 Bold Reports Migrate — strong platform, weak durability

**Preserve these.** They are good and the plan builds on them:

- **`StagedReportServer`** (`src/BoldMigrate.Api/Preview/StagedReportServer.cs:19-287`) serves the staging folder as a virtual Bold Reports server, so reports render and are edited in the real Bold Reports Viewer and Designer **before** anything touches the destination. This is the single best asset in the repository.
- `ReportStateMachine` with 50 explicit transitions (`src/BoldMigrate.Core/StateMachine/ReportStateMachine.cs:11-74`).
- `RenderValidationEngine` — headless Playwright Chromium with `Passed / DataSourceOffline / Failed / NeedsManualCheck / Skipped` classification.
- `DependencyVerifier` with subreport cycle detection; `UploadLayer`'s genuine 4-stage dependency-ordered upload and its real dry-run planner.
- `SecurityMiddleware` (CSRF double-submit, CSP, access token), `Redactor`, `OutboundUrlGuard`, path-traversal guards.
- CI that already enforces repository invariants (`.github/workflows/ci.yml`).

**These do not meet the bar:**

| Gap | Evidence |
|---|---|
| **Discovery is all-or-nothing** | `MigrationOrchestrator.cs:346-353` accumulates into `ConcurrentBag`s and flushes only at the end. Kill mid-discovery and every downloaded definition is orphaned on disk with nothing in the DB. |
| **No resume, only a reset** | `ExecuteAsync:53-113` resets `Uploading→Validated` and `Validating→Analysed`, logs `RUN-RESUME`, then heartbeats forever. **No work restarts.** The operator must notice and press the button again. |
| **A crash makes a run look _more_ complete** | `ExecuteAsync:73` maps `Uploading → Validated`. |
| **Reports stranded in `Validating` are never reset** | They are not in `IsEligibleForUpload` (`UploadLayer.cs:1187`), so they are permanently stuck. |
| **The idempotency key is write-only** | Written at `MigrationOrchestrator.cs:292`, indexed at `MigrationDbContext.cs:56`, **never read**. `EventCodes.UpldDuplicate` is never emitted. Crash-retry under the default `Skip` policy therefore creates **duplicates on the destination**. |
| **Nothing is cancellable** | `MigrationController.cs:334-349` passes `CancellationToken.None` deliberately; there is no `IHostApplicationLifetime` hookup, so the process always exits mid-flight. |
| **Credentials evaporate** | Default `CredentialMode.InMemory`; `InMemoryCredentialStore` persists only under `DpapiLocal`. After a restart the operator must re-enter both SSRS and Bold Reports credentials before even a manual recovery. |
| **Live log is a process-global 500-entry in-memory ring** | `MigrationLogger.cs:23,72-78`. Not per-run, not durable, shared across runs. |
| **`correlationId` is never supplied by any caller** | Every log line carries `Corr:00000000-0000-0000-0000-000000000000`. You cannot stitch an item's journey across stages. |
| **File logs are daily, unrotated, never pruned** | `FileLoggerProvider.cs`; `Logging.RetentionDays` (90) is dead config. Lines from all runs interleave. |
| **The support bundle contains no logs** | `DiagnosticsController.cs:20-55` → `run.json`, `reports.json`, `audit-events.json` only. |
| **14 event codes in use are not in the catalogue** | `DISC-PARTIAL`, `UPLD-PAUSED`, `UPLD-GATE-SKIP`, `VALD-START`, `VALD-NO-STAGED-FILE`, `VALD-NO-SOURCE-RENDER`, `VALD-NO-DEST-RENDER`, `VALD-STAGED-RENDER-ERR`, `CUT-DELTA-EDIT`, `DISC-ERROR`, `XFRM-ERROR`, `UPLD-ERROR`, `VALD-ERROR`, `RETRY-ERROR`. Nothing validates. |
| **`ErrorCatalogue` already promises resume to the customer** | `SYS-002`: *"Free space and resume; nothing already done will be repeated"*. `SYS-003`: *"has been resumed from where it left off. {resumedCount} items were already finished"*. **Neither code is raised anywhere.** The product already claims this capability in its own error text. |
| **`Blocked` is a terminal sink** | No transition out except `→Excluded`. Fixing a compatibility rule cannot rescue already-blocked reports. |
| **Metrics go nowhere** | `Meter("BoldMigrate")` with 10 instruments, **no exporter registered**, no `/metrics` endpoint; 4 instruments are never incremented at all. |
| **The load-bearing classes are untested** | ~106 tests total; **zero** for `MigrationOrchestrator`, crash/resume, `MigrationStoreRepository`, the `pragma_table_info` schema guards, retry/backoff, conflict policy or `DestinationClient`. `IdempotencyKeyTests` tests a hash function nothing uses. |
| **Invariant #4 is already violated** | `MigrationOrchestrator.cs:451` assigns `record.State` directly instead of calling `ReportStateMachine.Transition`. |
| **Rules are duplicated and nearly inert** | `data/compatibility-rules.json` plus a hard-coded C# copy in `CompatibilityRulesLoader.GetFallbackRules():90-112`, synced by hand. 12 of 13 rules are `Clean`/`NeedsReview`; **none** is `Blocked`; `CF-UNSUPPORTED-TYPE` has an empty xpath and never fires. The only thing producing `Blocked` today is an XML parse failure. XPath errors are swallowed by a bare `catch {}` (`TransformEngine.cs:271-274`), so a malformed rule silently matches nothing. |
| **`DestinationClient` guesses its own API** | `AuthenticateAsync:82-154` probes five candidate token endpoints; `CreateItemAsync` probes three. Failures are slow and ambiguous. |
| **Retry is not status-aware** | `UploadItemWithRetryAsync` retries a 400 validation failure three times with sleeps exactly like a 503. No `Retry-After`, no circuit breaker; the `SRC-009`/`DISC-THROTTLE` 429 story in the catalogue is unimplemented. |
| **Validation promises more than it does** | `RunFontCalibrationAsync:47-60` **does nothing** but log and return `true`. `VisualSimilarity` is hard-coded `null` (`ValidationEngine.cs:205`). `ValidationVisualSimilarityThreshold` and `ValidationPixelTolerance` are configurable and unused. Parameters are always empty (`:120`), so any report with required prompts lands in review. |

### 2.2 `LocalFolderMigrationService` is a trap

`src/BoldMigrate.Engine/LocalFolder/LocalFolderMigrationService.cs` (710 lines) is the existing file-based path. It does **not** implement `ISourceCatalog`, does **not** touch `IMigrationStore` (no run, no catalog item, no report record, no state machine, no audit events), and does **not** use staging, `TransformEngine`, `UploadLayer`, `ValidationEngine`, `DependencyVerifier` or `MigrationLogger`. It calls `DestinationClient` directly in a single-threaded `foreach` with no retry, no backoff, no conflict policy, no idempotency and no resume. Its logging is a `List<string>` capped at 1000 plus `File.AppendAllText`. The whole run is one `try/catch`; a fatal error returns `Success=false` and the operator starts over.

**It is a file-based _upload_ path, not a file-based _source_ path.** Building Crystal on it would create a third parallel pipeline inheriting every one of those deficiencies.

> **Decision D-1 — `LocalFolderMigrationService` is replaced.** The local folder becomes a real `ISourceCatalog` (`LocalRdlFolder`) and the service's upload half is deleted. Its genuinely useful outputs (`MigrationResult.csv`, `inventory.csv`, `item-results.json`, `migration-summary.md`) are promoted to engine-wide run exports (§6.5) available to **every** source kind. Its `ValidateFolderPath:83-126` (rejects `..`, UNC, `\\?\`, `\\.\`, enforces `AllowedLocalFolderRoots`) and `LoadXmlSafe:128-135` are correct and are lifted verbatim into shared helpers.

### 2.3 Crystal converter — strong engine, no product around it

**Preserve these.** They are better than typical for this class of tool:

- **A real compiler, not regex.** `CrystalFormulaTokenizer` (223 lines) → `CrystalFormulaParser` (566 lines; documented Crystal precedence, `local`/`global`/`shared` scoped variables, `For`, `Select…Case`, `ReDim`) → `VbExpressionEmitter` (1703 lines), which *translates* semantics rather than copying them: string `+`, `ToText`, rounding, `in`/range membership, 1-based → 0-based arrays, `Previous`.
- **Typed refusals, not TODOs.** There are **zero** TODO/FIXME markers in the tree. Gaps are thrown `FormulaNotTranslatableException`s carrying a reason.
- **The `Ledger`** (`src/Model/Ledger.cs:41`) registers *every leaf value* of the extraction XML as `Unmapped` by default and forces mappers to actively claim each one. Statuses: `Mapped / Approximated / NoEquivalent / NotApplicable / Unmapped`. **This is the best fidelity model in either repository** and is promoted to a Core concept in §7.
- **`RdlChecks.CheckBold`** round-trips the generated RDL through Bold's own `BoldReports.RDL.DOM.ReportDefinition` serializer — it proves Bold Reports can actually load the output.
- **`ExpressionValidator`** bisects an item's expressions against a live render to isolate the culprit; **`ImageComparer`** uses ink-based F1 with radius dilation and strip alignment to absorb font-rasterizer drift.
- Generic reflection extraction (`ObjectDumper`) with `ApiCoverage` reporting what the RAS API itself declined.

**These do not meet the bar:**

| Gap | Evidence |
|---|---|
| **No job model, no persisted state, no resume** | `console/modules/RDLConverter.cs:220-321` is an in-memory `for` loop over `Directory.GetFiles`. Kill at 490/500 and there is no record of which `.rpt` produced which `.rdl`, no resume point, and the next run re-enumerates all 500. |
| **Work is actively destroyed by default** | `keepEvidence` defaults to `false`; the working folder — extraction XML, `report.html`, `error.log`, snapshots, diffs — is deleted per report (`RDLConverter.cs:284`). `WorkFolders.DeleteStale()` explicitly treats interrupted-run leftovers as garbage. "Never lose work" and "delete the evidence unless a developer flag is set" are incompatible defaults. |
| **The perfect checkpoint is thrown away** | The extraction XML is exactly a resume artifact — `ConvertXmlWithResults` (`CrystalReportToSSRSConverterEngine.cs:113`) can resume from it — and the harness deletes it. |
| **Web job state is a `ConcurrentDictionary`** | `web/JobStore.cs:11`. Lost on restart → 404. Job folders under `%LOCALAPPDATA%\RptToRdlWeb\jobs\` leak forever; there is no reaper and no TTL. |
| **Untranslatable formulas vanish from the RDL** | `FormulaService.cs:155-160` records a sidecar failure and returns `null`; the caller leaves the property unset. **A reviewer opening the `.rdl` cannot tell that logic was lost.** |
| **Non-compiling expressions are silently rewritten and shipped** | `RdlExpressionValidator.ValidateAndRepair` (`RdlChecks.cs:42`) alters business logic unconditionally; only a warning line records it. |
| **Logging is 8 call sites and one span** | One `Activity` wraps the whole process (`console/Program.cs:47`), so `trace_id`/`span_id` are identical for every line and carry no information. Level hardcoded to `Information`. Destination hardcoded to `AppDomain.BaseDirectory\Logs` with write failures swallowed to `Debug.WriteLine` (`LocalOTelFileExporter.cs:50-53`) — **a standard user installing under `C:\Program Files` gets no logs at all and no indication of it.** |
| **No error catalogue, no stable codes** | Every failure is free-text English (`Block("RDL check: " + problems[0])`). Failures cannot be aggregated, trended, alerted on, or linked to a KB article. |
| **No redaction anywhere** | `grep -ri redact` returns nothing in the tree. `DATABASE_LOGONS` is plaintext JSON in `.env` beside the exe (`EnvFile.cs:45`) and is passed to child tools. A connection string in an exception message reaches stdout, `summary.html` and the log verbatim. |
| **Customer report definitions can be uploaded to a public demo site** | `designerMode` default `auto` falls through to `online` when no local browser or designer is found (`ReportJob.cs:461-463`), which POSTs the generated RDL to `https://demos.boldreports.com` (`Settings.cs:61,164`). |
| **Subprocess stream deadlock in all four recovery paths** | `ChartTemplateRecovery.cs:57-59`, and identically `CrossTabRecovery.cs:47`, `GroupNameRecovery.cs:40`, `MapRecovery.cs:69`: `ReadToEnd()` on stdout, then stderr, *then* `WaitForExit`. A child that fills the stderr pipe deadlocks the parent for the full 300 s (600 s for cross-tabs), after which the recovery is lost. `ProcessRunner.Start` and `web/ConverterRunner` already do this correctly with async reads. |
| **A library calls `Environment.Exit`** | `ConvertWithResults` → `Terminate(1)` on a licence failure, and `Terminate` calls `Console.ReadKey()` first when `Environment.UserInteractive` — **a hosted process would hang on a key press and then be killed.** The sibling `ConvertXmlWithResults:115-117` already throws instead, with a comment explaining exactly why. The fix was applied to one method and not the other. |
| **Exit code 2 renders as success** | `web/ConverterRunner.cs:135-137` maps exit 2 ("some reports need review or failed") to `JobState.Finished` → a green badge. |
| **Racy statics block parallelism** | `OTelLoggerSetup.currentReportName` is a plain mutable static (should be `AsyncLocal`); `LocalOTelFileExporter.logFilePath` is `public static` while the folder is instance; `OTelLogHelper.ErrorCount/WarningCount/LimitationCount` are non-atomic `public static int` and are read for the user-facing summary (`Result.cs:127-128`). |
| **Error classification by regex on English driver text** | `ReportJob.cs:669-693` decides *whether a report counts as failed* by regex-matching messages from six database drivers. A localized OS or a driver update silently reclassifies failures as passes. |
| **XXE invariant breached on attacker-supplied data files** | `DataMapper.cs:1508` uses `DtdProcessing.Ignore` with **no `XmlResolver = null`**; `XmlDataFile.cs:45` uses `Ignore` + null. The project's own `AGENTS.md` §3.3 mandates `Prohibit` **and** null. |
| **No content validation on upload** | `web/UploadPath.cs` is a genuinely thorough path validator (rejects rooted paths, `:`, `.`/`..`, invalid chars, trailing dot/space, DOS device names, and re-verifies containment after `GetFullPath`). But the only *content* gate is the `.rpt` extension — nothing checks the OLE compound-file magic before the bytes reach native `crpe32`. `OpenMcdf` is already referenced and could do this cheaply. |
| **No authentication on the web app** | No authN, no authZ, no user identity; any job's output is downloadable by GUID alone. Mitigated only by `AllowedHosts: "localhost"`. One conversion process-wide (`SemaphoreSlim(1,1)`); a second user waits with no position, no ETA and no cancel. |
| **Hardcoded `hasLinkedTables: true`** | `FormulaService.cs:84,124` — a report with unlinked tables gets the wrong scoping. |
| **Dead tautology in output naming** | `Pipeline.cs:134`: `string rdlBase = RdlNames.Identifier(baseName, "Report") == baseName ? baseName : baseName;` — both branches identical, so an invalid base name is never sanitized. |
| **Useless bitness diagnostic** | `BitVersionChecker.cs:354-364` computes `installedBitness` and `expectedExe` and **never uses them**. The user gets `"Error: Crystal Reports runtime bit version mismatch."` with no remedy — and the check fires identically when **no** Crystal runtime is installed, so a fresh machine is told "bit version mismatch". |
| **No machine-readable batch result** | The web layer gets one process exit code plus scraped stdout. There is no JSON manifest of `{report, status, rate, paths, reasons}`, so no API, no dashboard, and no retry-only-the-failures run. |

### 2.4 Documentation drift is a standing hazard

`converters/rpt-to-rdl/docs/AI-Assisted-Migration-Workflow.md` describes an engine that no longer exists: "85 regex passes", cross-tabs falling to `default: return null`, subreports as reference-only stubs, embedded images as a 1×1 GIF, no intermediate model. The current code has a real parser, `MapCrossTab` (`ItemMapper.cs:1289`) backed by a 1112-line `CrossTabRecovery`, `MapSubreport` emitting one RDL per subreport with path relinking, and a real `ImageCatalog`.

**That document is superseded by this specification and must be archived, not left to mislead.** Its still-valid content — the validation matrix, the success metrics and the risk register — is carried forward into §9.4, §13.1 and §15 here.

> **Decision D-2 — stale docs are a build failure.** The CI gate `docs-current` (§12.3) fails a pull request that changes a file named in a `<!-- describes: path/glob -->` marker in a `docs/` page without touching that page. The marker is the contract; a doc with no marker is exempt and must say so.

### 2.5 The harness was copied without its enforcement layer

`converters/rpt-to-rdl/` carries eight generic OpenSpec prompt and skill files (45 KB of upstream boilerplate, `metadata.generatedBy: "1.2.0"`, one of which references a skill — `openspec-sync-specs` — that does not exist in the repository) plus an `openspec/` tree.

The evidence is that the ceremony **was not sustained**: there is no `.openspec.yaml` in any change folder (so none was CLI-scaffolded), `openspec/specs/` holds three hand-written engineer briefs rather than synced capability specs, `changes/optimise-formula-conversion/` contains only a `code-map.md`, nothing has ever been archived, and the task file for T-075 states plainly that it was "written by hand (no openspec CLI here)".

Meanwhile the part that **does** work was not vendored at all. It lives in `D:\GitHub\converter-utilities\.agent\` and `scripts\`:

- **11 declarative gates** with `claim` / `command` / `parser` / `threshold` / `evidence` / `blocking` / `ratchet`, run by `.agent/tools/harness.py`, producing `.agent/evidence/<TASK>/gate-summary.json`.
- **`evidence-before-done`**: *"A task reaches `done` only when `.agent/evidence/<TASK>/gate-summary.json` has verdict `pass` **and** its recorded commit matches HEAD. An agent's report that work is complete is an assertion. The evidence file is a measurement."*
- **The claim → tool table** in `.agent/instructions.md`: *"For any claim a tool can measure, the tool decides — not you."* With the honest escape hatch: if no gate covers a claim, you may add a gate or write the claim marked `UNVERIFIED`; asserting it anyway is the worst thing you can do in the repository.
- **`.agent/catalogs/defects-converters.md`** — defect patterns **D1–D27** specific to .NET document converters, each with a detector (analyzer rule or `manual`).
- **`scripts/check-syncfusion-license.sh`** — asserts five things an LLM cannot be trusted to assert, redacting any match before printing.
- **`scripts/check-syncfusion-versions.sh`** — HintPath-vs-disk version-lock integrity, with a `KNOWN_RED` report-but-don't-fail list for pre-existing breakage.
- **A `notEmitted:` list** recording every gate deliberately *not* created and why: *"a gate that fails on unmodified code teaches everyone to ignore gates."*

> **Decision D-3 — port the enforcement layer, retire the ceremony.** §12 specifies exactly which gates move into `.github/workflows/ci.yml`, which agent definitions are adopted, and which parts of the control plane are deliberately **not** adopted and why.

---

## 3. Target architecture

### 3.1 The pipeline

```mermaid
flowchart LR
    subgraph Sources
        A1[SSRS REST v2.0]
        A2[SSRS SOAP 2010]
        A3[Local .rdl folder]
        A4[Crystal .rpt folder]
        A5[PowerPoint .pptx]
        A6[Word .docx]
    end
    A1 & A2 & A3 & A4 & A5 & A6 --> D[Discover<br/>ISourceCatalog]
    D --> C[Convert<br/>IDefinitionConverter<br/>NEW STAGE]
    C --> T[Transform<br/>TransformEngine]
    T --> V[Verify<br/>DependencyVerifier]
    V --> L[Validate<br/>RenderValidationEngine]
    L --> U[Upload<br/>UploadLayer]
    U --> X[Cutover]
    C -.findings.-> LG[(FidelityFindings)]
    T -.actions.-> LG
    D & C & T & V & L & U --> WQ[(WorkItems — durable queue)]
```

`Convert` is the only structural addition. Everything downstream of it operates on RDL exactly as it does today.

**Why a separate stage rather than conversion hidden inside the adapter.** Conversion is expensive (seconds to minutes per report, with child processes), it is the stage most likely to fail or be interrupted, and it produces the richest diagnostics. It needs its own work items, attempt counts, artifacts and resume point. Hiding it inside `GetDefinitionAsync` makes all of that invisible. For `SsrsRest`, `SsrsSoap` and `LocalRdlFolder` the stage is a pass-through that completes immediately and records `CONV-PASSTHROUGH`.

### 3.2 Source kind, not source API

`SourceApi { RestV2, Soap2010 }` conflates *protocol* with *source kind*. It is retained for backward compatibility on existing runs and superseded by:

```csharp
// src/BoldMigrate.Core/Enums/SourceKind.cs
public enum SourceKind
{
    SsrsRest = 0,
    SsrsSoap = 1,
    LocalRdlFolder = 2,   // replaces LocalFolderMigrationService (D-1)
    CrystalFolder = 3,
    PowerPointFolder = 4,
    WordFolder = 5,
}
```

```csharp
// src/BoldMigrate.Core/Models/SourceDescriptor.cs
public sealed record SourceDescriptor
{
    public required SourceKind Kind { get; init; }
    public string? ServerUrl { get; init; }     // SsrsRest, SsrsSoap
    public string? FolderPath { get; init; }    // *Folder kinds
    public bool Recursive { get; init; } = true;
    public NetworkCredential? Credential { get; init; }
    public IReadOnlyDictionary<string, string> Options { get; init; }
        = new Dictionary<string, string>();
}
```

`SourceDescriptor` replaces the `(baseUrl, NetworkCredential)` construction contract throughout. `OutboundUrlGuard.Check` and `HostResolver.Resolve` apply only when `ServerUrl` is set; `*Folder` kinds run `LocalFolderGuard.Check` instead — the validation lifted verbatim from `LocalFolderMigrationService.ValidateFolderPath:83-126`.

### 3.3 An adapter registry, not a static switch

`SourceAdapterFactory` is `static`, has a two-arm `switch`, and carries a **static mutable `AllowedHosts`** set once from `Program.cs:56`. It is replaced by DI:

```csharp
public interface ISourceAdapterProvider
{
    SourceKind Kind { get; }
    bool CanHandle(SourceDescriptor descriptor);
    Task<SourceProbeResult> ProbeAsync(SourceDescriptor d, CancellationToken ct);
    ISourceCatalog Create(SourceDescriptor d);
}
```

Six providers are registered as singletons and resolved by a `SourceAdapterResolver` that picks the first whose `CanHandle` returns true, preserving the existing REST→SOAP probe ladder for the two SSRS kinds. `AllowedHosts` moves onto `IOptionsMonitor<MigrationSettings>`.

`ISourceCatalog` itself (`src/BoldMigrate.Core/Interfaces/ISourceCatalog.cs:10-56`) is **unchanged** — it is already source-agnostic, and `SoapSourceAdapter` already proves four of its nine members may be no-ops. Two members are added:

```csharp
Task<SourceItemFormat> GetItemFormatAsync(string itemId, CancellationToken ct = default);
SourceCapabilities Capabilities { get; }
```

`SourceCapabilities` is a flags enum: `CanListFolders`, `CanReadParameters`, `CanReadPolicies`, `CanListSubscriptions`, `CanRenderSource`, `CanReportModifiedUtc`.

This closes a real existing bug. Because `SoapSourceAdapter:223-242` returns `Array.Empty<…>()` for parameters, policies and subscriptions, and the orchestrator wraps those calls in `try/catch` and treats success-with-zero as "has none", **a SOAP run today silently reports every report as having no parameters, no permissions and no subscriptions.** With `Capabilities`, the UI shows "not available over SOAP" instead of "none", and `DeltaSyncEngine` refuses to run against a source that cannot report `ModifiedUtc`.

### 3.4 The conversion contract

```csharp
public interface IDefinitionConverter
{
    SourceItemFormat InputFormat { get; }
    bool CanConvert(SourceItemFormat format);
    Task<ConversionResult> ConvertAsync(ConversionRequest request,
                                        IProgress<ConversionProgress> progress,
                                        CancellationToken ct);
}

public sealed record ConversionRequest
{
    public required Guid RunId { get; init; }
    public required Guid CatalogItemId { get; init; }
    public required string InputPath { get; init; }   // the staged original
    public required string WorkRoot { get; init; }    // durable, per item — never auto-deleted
    public required string OutputRoot { get; init; }  // staging destination
    public required Guid CorrelationId { get; init; }
    public IReadOnlyDictionary<string, string> Options { get; init; }
        = new Dictionary<string, string>();
}

public sealed record ConversionResult
{
    public required ConversionOutcome Outcome { get; init; } // Converted | ConvertedWithGaps | Blocked | Failed
    public required IReadOnlyList<string> OutputRelativePaths { get; init; } // main + subreports
    public required IReadOnlyList<FidelityFinding> Findings { get; init; }
    public required IReadOnlyList<ConversionArtifact> Artifacts { get; init; }
    public string? BlockReasonCode { get; init; }  // an ErrorCatalogue code, never free text
    public required TimeSpan Duration { get; init; }
}
```

Three implementations ship: `PassthroughRdlConverter`, `CrystalDefinitionConverter`, `OfficeDefinitionConverter`. All three are thin; the work happens in a worker process (§4).

### 3.5 Project layout

```
src/
  BoldMigrate.Core/             + SourceKind, SourceDescriptor, SourceCapabilities,
                                  FidelityFinding, MapStatus, WorkItem, RunStage,
                                  ISourceAdapterProvider, IDefinitionConverter
  BoldMigrate.Infrastructure/   + LocalFolderSourceAdapter, CrystalFolderSourceAdapter,
                                  OfficeFolderSourceAdapter, WorkItemRepository
  BoldMigrate.Engine/           + Conversion/  (ConversionStage, WorkerClient, WorkerPool)
                                  Execution/   (DurableScheduler, LeaseManager, ResumeCoordinator)
  BoldMigrate.Api/              + SourcesController, WorkController, SSE endpoint, UI
  BoldMigrate.Workers.Protocol/ NEW — netstandard2.0, the JSON contract shared by both sides
  BoldMigrate.Workers.Crystal/  NEW — net48, x86 + x64, wraps converters/rpt-to-rdl engine
  BoldMigrate.Workers.Office/   NEW — net10, wraps ppt-to-rdl / word-to-rdl
```

`BoldMigrate.Workers.Protocol` targets `netstandard2.0` precisely so the `net48` Crystal worker and the `net10.0` host can reference the same contract types. It is the only project both sides share.

**`converters/rpt-to-rdl/src/` is referenced, not forked.** `BoldMigrate.Workers.Crystal` takes a project reference to `CrystalReportToSSRSConverterEngine.csproj`. The Crystal console and its web UI remain standalone developer tools and are **not** shipped in the Bold Reports Migrate installer.

---

## 4. The Crystal source — design

### 4.1 The constraint that dictates everything

The Crystal engine is `net48`, loads SAP Crystal Reports for Visual Studio 13.x by late-bound reflection out of the GAC, drives the native `crpe32` print engine on an **STA thread**, requires a **bitness-matched** Crystal runtime MSI, uses `System.Drawing`, and shells out to `taskkill`. Bold Reports Migrate is `net10.0` and runs on Linux in a container.

These cannot be reconciled in one process. They must not be.

> **Decision D-4 — conversion runs out-of-process, always.** `BoldMigrate.Workers.Crystal` is a separate executable, shipped in both x86 and x64, communicating with the host over a JSON line protocol on stdin/stdout plus files on disk. The host never loads a Crystal assembly, never depends on `net48`, and is never killed by a crash in `crpe32`.

This also solves four existing problems at once: the `Environment.Exit` in `ConvertWithResults` can only kill the worker; the racy statics (`currentReportName`, `ErrorCount`) become per-process and therefore safe; `legacyCorruptedStateExceptionsPolicy` stays confined to the worker's `App.config`; and bitness selection becomes a per-item routing decision rather than a process-wide one.

### 4.2 Worker protocol

One worker handles one item at a time and is recycled per item by default (`Conversion.RecycleWorkerPerItem = true`), because the Crystal runtime accumulates native state. The host maintains a pool of size `Conversion.MaxParallel` (default 2; see §4.6).

**Host → worker** (stdin, one JSON object, then EOF):

```json
{ "protocol": 1, "command": "convert",
  "runId": "…", "catalogItemId": "…", "correlationId": "…",
  "inputPath": "…\\0-source\\Invoice.rpt",
  "workRoot": "…\\work\\<catalogItemId>",
  "outputRoot": "…\\staging",
  "options": { "keepEvidence": "true", "designerMode": "off" },
  "timeoutSeconds": 600 }
```

**Worker → host** (stdout, one JSON object per line, newline-delimited):

```json
{ "type": "progress", "phase": "Extract", "percent": 20, "detail": "…" }
{ "type": "finding",  "path": "Report/Section/Details/Field3/SuppressIfDuplicated",
  "construct": "SuppressIfDuplicated", "status": "NoEquivalent",
  "detail": "RDL has no per-field duplicate suppression.", "article": "…" }
{ "type": "log", "level": "Warning", "code": "CONV-EXPR-REPAIRED", "message": "…" }
{ "type": "result", "outcome": "ConvertedWithGaps",
  "outputs": ["Invoice.rdl", "Invoice.Sub1.rdl"],
  "artifacts": [ { "kind": "ExtractionXml", "path": "Invoice.report.xml" } ],
  "durationMs": 48213 }
```

**Mandatory properties of this protocol:**

1. **stdout is the protocol; stderr is diagnostics.** Both are drained **asynchronously and concurrently**. This is explicitly the fix for the deadlock in `ChartTemplateRecovery.cs:57-59` and its three siblings, which is reproduced as a regression test (§14).
2. **Nothing is printed to the console by the worker** except protocol lines. The engine's `Console.WriteLine` calls (`Pipeline.cs:75,80,85,109,122,218,226,348-352`) are routed through an `IConversionSink` that emits `log` lines.
3. **Every `log` line carries a catalogued code.** No free-text failures cross the boundary.
4. **The worker never calls `Environment.Exit` on a recoverable condition.** `Terminate` is replaced with a thrown `ConversionAbortedException` carrying `LIC-001`; the fix already applied at `ConvertXmlWithResults:115-117` is extended to `ConvertWithResults`.
5. **`Console.ReadKey()` is removed from every non-interactive path.**
6. **The worker exits 0 on a protocol-complete run regardless of conversion outcome.** Outcome is in the `result` line. A non-zero exit means the protocol broke. This is the fix for `ConverterRunner.cs:135-137` treating exit 2 as success.
7. **Timeout and kill are the host's job**, via `Process.Kill(entireProcessTree: true)` — never `taskkill`.

### 4.3 Preflight and routing

Before a Crystal run starts, `CrystalPreflight` produces a machine report, surfaced as a UI panel and written into the support bundle:

| Probe | Failure code | Behaviour |
|---|---|---|
| OS is Windows | `CRY-001` | Block the run with a clear message; the Linux container cannot migrate Crystal. |
| Crystal runtime present (GAC `CrystalDecisions.CrystalReports.Engine`, token `692fbea5521e1304`) | `CRY-002` | Block; message names the exact MSI (`CRRuntime_{32\|64}bit_13_0_*.msi`) and links the prerequisite article. |
| Installed bitness | — | **Routes** work to `BoldMigrate.Workers.Crystal.x86.exe` or `.x64.exe`. |
| Both bitnesses absent | `CRY-003` | Block. |
| Bold Reports licence valid | `LIC-001` | Block. |
| `crpe32.dll` loadable on an STA thread | `CRY-004` | Block with the native error. |
| Optional: LocalDB, Chromium, designer host | `CRY-W01..W03` | Warn and name what is degraded. |

This replaces `BitVersionChecker.cs:354-364`, which computes a diagnosis and discards it, and which reports "bit version mismatch" when nothing is installed at all. The preflight distinguishes *absent* from *mismatched* and always states the remedy.

### 4.4 Discovery for a folder source

`CrystalFolderSourceAdapter` enumerates `*.rpt` under `FolderPath` (optionally recursive), and for each file:

- Validates the path with `LocalFolderGuard`.
- **Validates the content**, not just the extension: the file must be a valid OLE compound document, checked with the already-referenced `OpenMcdf` before any byte reaches `crpe32`. Failure → `CatalogItem` recorded with `ItemType.Unsupported` and `SRC-010`, never passed to the worker. This closes gap S1 in §2.3.
- Computes SHA-256 as the `SourceContentHash`.
- Maps the directory tree to destination categories exactly as the SSRS folder hierarchy is mapped today.
- Reports `Capabilities = CanListFolders | CanReportModifiedUtc` only. Parameters, policies, subscriptions and source render are **not** claimed, so the UI shows "not available for this source" rather than "none".

### 4.5 Where the fidelity ledger comes from

The engine's `Ledger` already records exactly the right thing. `BoldMigrate.Workers.Crystal` serialises it to `finding` lines. The mapping is direct:

| Crystal `MapStatus` | Core `MapStatus` | Report bucket contribution |
|---|---|---|
| `Mapped` | `Mapped` | none |
| `Approximated` | `Approximated` | `AutoFixed` |
| `NoEquivalent` | `NoEquivalent` | `NeedsReview` |
| `NotApplicable` | `NotApplicable` | none |
| `Unmapped` | `Unmapped` | **`NeedsReview`**, and counts toward the `no-silent-drop` gate |

`Unmapped` means "a gap in this tool" — it is the status the ledger assigns by default when no mapper claimed a value. Surfacing it is the whole point (§7).

### 4.6 Throughput and the honest number

Crystal conversion is not fast and must not be advertised as such. Per report the worker performs extraction, mapping, expression compilation, an RDL round-trip through the Bold DOM, and — when evidence is enabled — a Crystal PDF export, a Bold render, and image comparison. The existing timeouts are `TimeoutSeconds = 600` and `DesignerSeconds = 90`.

`Conversion.MaxParallel` defaults to **2** and is capped at `min(4, ProcessorCount/2)`. The limit is not CPU; it is the native print engine and the per-process Crystal runtime footprint. The UI shows a measured rolling estimate (median of the last 20 items) rather than a fixed figure, and the preflight panel states plainly that Crystal conversion is minutes-per-report, not seconds.

### 4.7 PowerPoint and Word

`OfficeDefinitionConverter` wraps `converters/ppt-to-rdl` and `converters/word-to-rdl` behind the same `IDefinitionConverter` contract and the same worker protocol, in `BoldMigrate.Workers.Office` (net10, no bitness or COM constraint, so the pool may be wider).

These are **Phase 4** (§13) and are deliberately scoped after Crystal, for three reasons: they have no equivalent of Crystal's `Ledger`, so the fidelity model must be built for them rather than lifted; `word-to-rdl/web` carries known defects already catalogued upstream (`D14` path traversal in `ConversionController.cs`, `D15` missing size cap, `D20` sync-over-async, `D22` reserved exception types); and the semantic distance from a slide or a document to a report definition is far greater than from a Crystal report, so the honest expectation is "a layout starting point", not "a migrated report". The published documentation must say exactly that.

---

## 5. Durable execution and resume

This is the heart of the specification and the largest change.

### 5.1 The model

Every stage becomes a producer of `WorkItem` rows. The scheduler is a durable loop that claims, leases, executes and completes them. Resume is not a special path — it is the normal path after a restart, because the queue is in the database.

```csharp
public sealed class WorkItem
{
    public Guid Id { get; set; }
    public Guid RunId { get; set; }
    public Guid? CatalogItemId { get; set; }     // null for run-scoped work
    public MigrationStage Stage { get; set; }
    public WorkItemStatus Status { get; set; }   // Pending | Leased | Succeeded | Failed | Skipped | Cancelled
    public int Attempt { get; set; }
    public int MaxAttempts { get; set; }
    public string? LeaseOwner { get; set; }      // instance id
    public DateTime? LeaseExpiresUtc { get; set; }
    public string? InputHash { get; set; }       // SHA-256 of the input this item consumed
    public string? OutputHash { get; set; }
    public string? ErrorCode { get; set; }       // ErrorCatalogue code
    public string? ErrorDetail { get; set; }     // redacted
    public Guid CorrelationId { get; set; }
    public DateTime CreatedUtc { get; set; }
    public DateTime? StartedUtc { get; set; }
    public DateTime? CompletedUtc { get; set; }
    public int Sequence { get; set; }            // ordering within a stage
}
```

### 5.2 Claim, lease, complete

```mermaid
stateDiagram-v2
    [*] --> Pending
    Pending --> Leased: claim (lease = now + LeaseSeconds)
    Leased --> Succeeded: complete
    Leased --> Failed: attempt >= MaxAttempts
    Leased --> Pending: fail with attempts left, or lease expired
    Leased --> Cancelled: operator cancel
    Pending --> Skipped: gated out (e.g. Blocked, Excluded)
    Failed --> Pending: operator retry
```

The claim is a single atomic SQLite statement. This is what makes resume correct rather than hopeful:

```sql
UPDATE WorkItems
   SET Status = 'Leased',
       LeaseOwner = @instance,
       LeaseExpiresUtc = @now + @leaseSeconds,
       Attempt = Attempt + 1,
       StartedUtc = COALESCE(StartedUtc, @now)
 WHERE Id = (
   SELECT Id FROM WorkItems
    WHERE RunId = @runId AND Stage = @stage
      AND (Status = 'Pending'
        OR (Status = 'Leased' AND LeaseExpiresUtc < @now))
    ORDER BY Sequence
    LIMIT 1)
RETURNING *;
```

A crashed instance's leases simply expire (`Execution.LeaseSeconds`, default 300, refreshed by a heartbeat every 60 s while work is in flight). **No startup scan is strictly required for correctness** — but one runs anyway, to report accurately and to raise `SYS-003` (§5.5).

### 5.3 Incremental discovery

The all-or-nothing flush at `MigrationOrchestrator.cs:346-353` is replaced. Discovery writes in batches of `Execution.FlushBatchSize` (default 50) inside a single transaction per batch, in this order:

1. Write the staged bytes (`__originals/` and the working copy) to disk and `fsync`.
2. In one transaction: insert the `CatalogItem` rows, insert the `ReportRecord` rows, insert the next-stage `WorkItem` rows, update the run's discovery cursor.

The ordering matters: bytes first, then the row that points at them. A crash between the two leaves an orphaned file, which the next discovery pass detects by content hash and reuses rather than re-downloading. A crash in the other order would leave a row pointing at nothing.

Discovery itself becomes resumable by recording a cursor (`MigrationRun.DiscoveryCursor`, the last-completed source path in a stable sort order) so a re-trigger continues rather than re-enumerating.

> **CI gate `no-deferred-flush`:** fails if a `ConcurrentBag` or `List<T>` accumulated inside a `Parallel.ForEachAsync`/`foreach` over catalog items is written to the store only after the loop. Detected by a Roslyn analyzer over `BoldMigrate.Engine`.

### 5.4 Idempotent upload — making the existing key load-bearing

Today `IdempotencyKey` is computed, stored, indexed and **never read**, and `DestinationItemId` is written only *after* a successful create. The crash window between "destination accepted the create" and "we recorded its id" is wide open, and under the default `Skip` policy a retry creates a duplicate.

The fix is a two-phase intent, which is why the upload work item carries `InputHash`:

```
1. Begin:     insert/update UploadIntent { CatalogItemId, IdempotencyKey, State=Intended,
                                           DestinationPath, StartedUtc }  -- committed
2. Reconcile: if State == Intended on entry (i.e. we crashed last time), ASK the destination
              whether DestinationPath exists with this content hash before creating.
              If it does -> record its id, State=Confirmed, log UPLD-DUPLICATE, done.
3. Create:    POST to the destination.
4. Confirm:   update UploadIntent { DestinationItemId, State=Confirmed, CompletedUtc }
              and CatalogItem.DestinationItemId  -- one transaction, committed
```

`EventCodes.UpldDuplicate` finally fires. The reconcile step uses the existing `DestinationClient.GetItemsAsync`, so it costs one listing per interrupted item, not per item.

> **Decision D-5 — the default conflict policy for a *resumed* run is `Reconcile`, not `Skip`.** `Skip` is correct for a fresh run against a dirty destination; it is wrong after a crash, because it cannot distinguish "already there because we put it there 20 seconds ago" from "already there because someone else did".

### 5.5 What a restart actually does

`ResumeCoordinator`, running at startup before the scheduler, replaces `ExecuteAsync:53-113` entirely:

1. Find runs whose `Status` is any active value (not `CutOver`, not `Abandoned`).
2. Expire stale leases (`Status = Leased AND LeaseExpiresUtc < now` → `Pending`). **Attempt is not incremented for a lease expiry caused by shutdown** — `WorkItem.Attempt` is only incremented on a genuine claim, and a crash-interrupted attempt is counted once, not twice.
3. Reconcile `UploadIntent` rows in `Intended` (§5.4).
4. Recompute `MigrationRun.Status` **from the work items**, never by a hard-coded mapping. The `Uploading → Validated` reset at `ExecuteAsync:73` is deleted; it made a crashed run look more complete than it was.
5. Reset report records stranded in transient states — `Uploading` **and `Validating`** (the latter is the bug that strands reports permanently today).
6. Restore `IsPaused` from the persisted `MigrationRun.IsPaused` column. `_pausedRuns` as an in-memory dictionary is deleted; a paused run must stay paused across a restart.
7. Raise **`SYS-003`** with the real counts — the code whose message already reads *"has been resumed from where it left off. {resumedCount} items were already finished"*.
8. **Resume automatically** if `Execution.AutoResume` is true (the default) and credentials are available; otherwise surface a **Resume** banner in the UI (§9.3) with the exact counts.

### 5.6 Credentials must survive a restart

Auto-resume is meaningless if the credentials are gone. Today the default `CredentialMode.InMemory` loses both the SSRS credential and the Bold Reports bearer token on restart.

> **Decision D-6 — `CredentialMode.DpapiLocal` becomes the default** (DPAPI on Windows, AES-GCM key file with `0600` permissions on Linux), with `InMemory` available for operators who prefer to re-enter credentials. A run started under `InMemory` records that fact, and on restart the Resume banner says plainly: *"Credentials were not stored. Re-enter them to resume; 4,312 of 5,000 reports are already finished and will not be repeated."*

This is a security-relevant default change and requires an ADR (`docs/decisions/004-durable-credentials-default.md`).

### 5.7 Cancellation and graceful drain

`CancellationToken.None` in `MigrationController.QueueBackgroundWork:334-349` is replaced by a token linked to `IHostApplicationLifetime.ApplicationStopping` and to a per-run `CancellationTokenSource` held by the scheduler.

- **Operator cancel** (`POST /runs/{id}/cancel`) cancels the run token. In-flight items finish or abort; the item being worked is released back to `Pending`; the run goes to `Cancelled`.
- **Host shutdown** triggers a drain: stop claiming new items, let in-flight items finish within `Execution.DrainSeconds` (default 30), release the rest, flush logs, and only then exit. Never a hard kill mid-write.
- **Per-item timeout** is enforced by the scheduler, not by the worker.

### 5.8 Settings

| Key | Default | Bounds | Meaning |
|---|---|---|---|
| `Execution.LeaseSeconds` | 300 | 60–3600 | Work item lease duration |
| `Execution.HeartbeatSeconds` | 60 | 15–600 | Lease refresh interval |
| `Execution.FlushBatchSize` | 50 | 1–500 | Discovery commit batch |
| `Execution.DrainSeconds` | 30 | 5–300 | Graceful shutdown window |
| `Execution.AutoResume` | `true` | — | Resume without operator action |
| `Execution.MaxAttempts` | 3 | 1–10 | Default per work item |
| `Conversion.MaxParallel` | 2 | 1–`min(4, cores/2)` | Concurrent conversion workers |
| `Conversion.TimeoutSeconds` | 600 | 60–3600 | Per-item conversion timeout |
| `Conversion.RecycleWorkerPerItem` | `true` | — | Recycle the worker process per item |
| `Conversion.KeepEvidence` | **`true`** | — | **Default flipped** — see §6.4 |

---

## 6. Logging, diagnostics and audit

### 6.1 The log schema

Every log line, in both the host and the workers, carries:

```
timestamp | level | eventCode | runId | stage | catalogItemId | correlationId |
attempt | durationMs | outcome | itemPath | message
```

`correlationId` is **mandatory and non-default**. It is generated once per work item and flows into the worker through the protocol. Its absence is a build failure:

> **CI gate `correlation-id-required`:** fails if any `MigrationLogger.Log` call site omits `correlationId`, or if any `ILogger` call inside `BoldMigrate.Engine` bypasses `MigrationLogger`. This is the gate that would have caught every call site today passing `Corr:00000000-…`.

### 6.2 Destinations

| Sink | Path | Rotation | Purpose |
|---|---|---|---|
| Per-run text | `logs/runs/{runId}/run.log` | size 32 MB × 10 | Human reading, support |
| Per-run structured | `logs/runs/{runId}/events.jsonl` | size 32 MB × 10 | Machine reading, bundle |
| Host-wide | `logs/boldmigrate-{yyyyMMdd}.log` | **retention honoured** | Startup, health, cross-run |
| Worker | `logs/runs/{runId}/workers/{catalogItemId}.log` | per item | Conversion diagnostics |
| Live feed | SSE from `events.jsonl` tail | — | UI (§9.3) |

Three fixes to existing behaviour:

1. **`Logging.RetentionDays` is honoured.** A startup sweep deletes run log directories and host logs older than the setting (default 90), logging what it deleted. The setting is live config today and nothing reads it.
2. **Log-write failure is never silent.** The worker's `LocalOTelFileExporter.Export` catch at `:50-53` swallows to `Debug.WriteLine`, so a standard user installing under `C:\Program Files` gets no logs and no warning. Log paths are resolved to a per-user writable location by default, and a write failure raises `SYS-005` to the UI and health check.
3. **The in-memory ring is per-run and backed by the file.** `MigrationLogger`'s process-global 500-entry static queue is replaced by a per-run bounded buffer whose only job is to serve the SSE feed; the durable record is `events.jsonl`.

### 6.3 Event code governance

`EventCodes` has 49 catalogued codes; **14 more are in use and uncatalogued**. New areas are needed for the new stages.

> **CI gate `event-codes-catalogued`:** a Roslyn analyzer collects every string literal passed as an `eventCode` argument and fails on any that is not a member of `EventCodes` with an `EventDefinition`. Retire-don't-reuse is already the documented contract (`EventCodes.cs:10`); this makes it enforceable.

New code areas:

| Prefix | Area | Examples |
|---|---|---|
| `CONV-` | Conversion stage | `CONV-START`, `CONV-DONE`, `CONV-PASSTHROUGH`, `CONV-GAPS`, `CONV-WORKER-CRASH`, `CONV-TIMEOUT`, `CONV-EXPR-REPAIRED`, `CONV-EXPR-DROPPED`, `CONV-PREFLIGHT-FAIL` |
| `WORK-` | Durable queue | `WORK-CLAIM`, `WORK-LEASE-EXPIRED`, `WORK-RETRY`, `WORK-EXHAUSTED`, `WORK-CANCELLED` |
| `RESUME-` | Resume | `RESUME-START`, `RESUME-RECONCILE`, `RESUME-CREDENTIALS-MISSING`, `RESUME-COMPLETE` |
| `FID-` | Fidelity ledger | `FID-UNMAPPED`, `FID-APPROXIMATED`, `FID-NOEQUIV` |

The 14 existing uncatalogued codes are added to the catalogue in the same change, with their current meanings, not renamed.

### 6.4 Evidence is kept by default

The Crystal harness deletes the working folder per report unless `keepEvidence` is set, and `WorkFolders.DeleteStale()` sweeps interrupted runs as garbage. That is incompatible with P1.

> **Decision D-7 — `Conversion.KeepEvidence` defaults to `true`.** Per-item evidence (extraction XML, `report.html`, snapshots, diffs, `error.log`) is written under `work/{runId}/{catalogItemId}/` and retained until the run is cut over or abandoned **and** `Staging.DeleteOnClose` applies. The extraction XML in particular is a genuine checkpoint: `ConvertXmlWithResults` can resume from it without re-reading the `.rpt`, which is the expensive half.
>
> `Staging.DeleteOnClose` also defaults to **`false`**, with an explicit "Archive and delete staging" action at cutover that first writes a `run-archive.zip`. Today it defaults to `true` and `CompleteCutoverAsync`/`AbandonRunAsync` delete the entire staging tree **including `__originals/`** with no archive option.

Disk is the cheap resource here; a re-migration is not. The settings page states the retention policy and shows current usage.

### 6.5 Run exports

Promoted from `LocalFolderMigrationService` to engine-wide, produced for **every** source kind at the end of each stage and on demand:

| File | Content |
|---|---|
| `inventory.csv` | Every discovered item: path, type, source format, size, hash, state |
| `item-results.json` | Machine-readable per-item outcome: stage, status, attempts, error code, destination id, fidelity counts |
| `fidelity.csv` | Every `FidelityFinding`: item, path, construct, status, detail, article |
| `migration-summary.md` | Human summary: counts by state and bucket, top limitation reasons, timings |
| `MigrationResult.csv` | Backward-compatible flat result for existing customer scripts |

`item-results.json` is the machine-readable batch contract the Crystal console lacks entirely today — the thing that makes a retry-only-the-failures run possible.

### 6.6 Support bundle v2

Today the bundle is three JSON files and **no logs**. The new bundle (`GET /api/diagnostics/runs/{id}/support-bundle`) contains:

```
run.json                 reports.json              audit-events.json
work-items.json          upload-intents.json       transform-actions.json
upload-attempts.json     validation-results.json   fidelity-findings.json
settings.redacted.json   compatibility-rules.json  environment.json
preflight.json           logs/run.log              logs/events.jsonl
logs/workers/*.log       inventory.csv             item-results.json
migration-summary.md     versions.json
```

`environment.json` carries OS, runtime versions, Crystal runtime presence and bitness, Playwright/Chromium presence, disk free space, and the Bold Reports server version. `versions.json` carries the product version, commit, rules version and `BoldReports.*` package version.

**Everything in the bundle passes through `Redactor` on the way in**, and a bundle test asserts that a bundle built from a run seeded with known secrets contains none of them (§14).

### 6.7 Metrics and health

`MigrationMetrics` has 10 instruments, no exporter and no endpoint; four are never incremented. Fix: register the OpenTelemetry Prometheus exporter, expose `GET /metrics` (gated behind `ApiAccessToken`), increment the four dead instruments, and add `boldmigrate_workitems_total{stage,status}`, `boldmigrate_resume_total`, `boldmigrate_conversion_duration_seconds{sourceKind}` and `boldmigrate_fidelity_findings_total{status}`.

`MigrationHealthChecks` gains: work-item queue depth and oldest-pending age, stale-lease count, conversion worker pool health, and log-write capability (the `SYS-005` probe).

### 6.8 Redaction must cross the worker boundary

`Redactor` is good (five compiled patterns: connection-string keys, `Bearer`, `Authorization`, JSON secret fields, `<PassWord>`), but it lives in `BoldMigrate.Engine` and the Crystal tree has **no redaction at all** while handling `DATABASE_LOGONS` in plaintext.

> **Decision D-8 — `Redactor` moves to `BoldMigrate.Core` and is applied in the worker before any line is written to stdout or to a worker log.** Database logons move out of plaintext `.env` into `ICredentialStore`, passed to the worker through an ephemeral environment variable, never written to disk by the worker, and never echoed. The `.env` path is read for one more release with a deprecation notice, matching the precedent already set for `BoldLicense.txt`.

---

## 7. The fidelity ledger — the honesty contract

### 7.1 Model

```csharp
public enum MapStatus { Unmapped, Mapped, Approximated, NoEquivalent, NotApplicable }

public sealed class FidelityFinding
{
    public Guid Id { get; set; }
    public Guid RunId { get; set; }
    public Guid CatalogItemId { get; set; }
    public string Path { get; set; }        // "Report/Details/Field3/SuppressIfDuplicated"
    public string Construct { get; set; }   // "SuppressIfDuplicated"
    public MapStatus Status { get; set; }
    public string? Detail { get; set; }     // why, in one sentence, redacted
    public string? ArticleUrl { get; set; } // mandatory for NoEquivalent and Unmapped
    public string? SourceExcerpt { get; set; } // e.g. the Crystal formula, redacted
}
```

### 7.2 The rules

1. **Default is `Unmapped`.** A construct the tool did not actively claim is a gap in the tool, recorded as such. This is lifted directly from `Ledger.cs:72` and is the mechanism that makes coverage measurable rather than asserted.
2. **`NoEquivalent` and `Unmapped` must carry an `ArticleUrl`.** This mirrors the existing invariant that every compatibility rule must have a non-empty `article` (`CompatibilityRulesLoader.cs:70-73`, already enforced in CI).
3. **A dropped expression leaves a visible marker in the RDL.** Where `FormulaService.cs:155-160` currently returns `null` and the property is simply left unset, the converter instead emits a textbox value of:
   ```
   =" [BOLDMIGRATE: formula not converted — see fidelity report] "
   ```
   plus an `rd:` annotation carrying the finding id. The report still opens, still renders, and **visibly declares the gap** rather than quietly losing it. A setting (`Conversion.MarkerStyle = Visible | Annotation | None`) lets a customer choose annotation-only once they have reviewed, but `None` logs `CONV-MARKERS-DISABLED` on every run.
4. **A repaired expression is a finding, not a silent fix.** `RdlExpressionValidator.ValidateAndRepair` records `Approximated` with the before and after, and `Conversion.RepairExpressions` can be set to `false` to make the report fail loudly instead.
5. **Bucket contribution is mechanical**, per the table in §4.5. The operator never has to guess whether "AutoFixed" means something was changed.

### 7.3 The gate

> **CI gate `no-silent-drop`:** the golden-corpus run (§14.3) asserts that for every sample report, `count(extraction leaf values) == count(FidelityFindings)`. A leaf value with no finding is an unrecorded drop and fails the build. This is the gate that converts "we think we convert most things" into a measurement.

### 7.4 From ledger to customer documentation

The Crystal team already built the right mechanism: `converters/rpt-to-rdl/docs/help-site/what-changed.md` re-audits every limitation on the live help site against what the converter does today and marks each **Removed / Narrowed / Kept**, plus a second table of limitations that must be *added*. It is explicitly "for the documentation team, not for publishing".

> **Decision D-9 — the published limitations page is generated from the ledger vocabulary, not written by hand.** A release task runs the golden corpus, aggregates `FidelityFinding` by `(Construct, Status)`, and produces `docs/help-site/limitations.generated.md`. The documentation team edits prose around it; the *list* is derived. `what-changed.md` becomes the diff between the previous release's generated list and this one, and is a required release artifact.

This is what makes P4 real: the customer-facing limitation list cannot drift from what the tool actually does, because it is the same data.

---

## 8. Transform and compatibility for multiple sources

### 8.1 Rules become source-aware and data-driven

`compatibility-rules.json` rules are RDL XPaths, and the `code → FeatureTag` mapping is a **hard-coded C# `switch` inside `TransformEngine.cs:234-248`**. Both must change.

Rule shape v2 (the loader accepts v1 and upgrades in memory):

```json
{
  "version": "2027.1.0",
  "rules": [
    { "code": "CF-ASSEMBLY",
      "appliesTo": ["SsrsRest", "SsrsSoap", "LocalRdlFolder"],
      "stage": "Transform",
      "xpath": "//*[local-name()='CodeModule']",
      "bucket": "NeedsReview",
      "featureTag": "Custom assembly",
      "message": "Uses custom assemblies — needs review.",
      "article": "https://support.boldreports.com/kb/custom-assemblies" },

    { "code": "CR-SUBREPORT-ONDEMAND",
      "appliesTo": ["CrystalFolder"],
      "stage": "Convert",
      "findingConstruct": "OnDemandSubreport",
      "bucket": "NeedsReview",
      "featureTag": "On-demand subreport",
      "message": "On-demand subreports become inline subreports.",
      "article": "https://support.boldreports.com/kb/crystal-subreports" }
  ]
}
```

Changes: `appliesTo` scopes a rule to source kinds; `featureTag` is **data**, deleting the engine `switch`; `stage` lets a rule match either an RDL XPath or a `FidelityFinding` construct; the hard-coded C# fallback copy (`GetFallbackRules():90-112`) is **deleted** in favour of an embedded resource built from the same JSON file, so there is exactly one copy.

Two further fixes: the bare `catch {}` around XPath evaluation (`:271-274`) becomes a logged `XFRM-RULE-ERROR` and marks the rules file degraded — a malformed rule must not silently match nothing; and **all** matching rules are retained on the record rather than only the last one, so `BlockReasonCode` becomes `BlockReasonCodes` (a JSON array) with `Message` and `ArticleUrl` persisted alongside. The UI can then show what was found without re-reading `/api/settings/rules`.

### 8.2 `Blocked` stops being a dead end

`Blocked` has no outgoing transition except `→Excluded`, so fixing a rule cannot rescue blocked reports. Add `Blocked → Analysed` to `ReportStateMachine`, guarded so it is reachable only through an explicit `POST /runs/{id}/reclassify` that re-runs transform with the current rules.

### 8.3 Transform gains the retry loop its setting already promises

`Transform.MaxAutoFixAttempts` (default 3) exists in settings and **is never read**; `attempt` is hard-coded to `1` at `TransformEngine.cs:51`. Either implement the loop or delete the setting. The specification implements it: a transform that produces a `Blocked` bucket for a *fixable* reason (schema namespace, BOM, broken reference with a unique candidate) retries up to the configured limit, recording a `TransformAction` per attempt with the real `AttemptNumber`.

---

## 9. Validation across source kinds

### 9.1 The problem

`ValidationEngine` compares a **CSV render from the SSRS source** against the migrated copy. For Crystal, PowerPoint and Word there is no equivalent source render inside the engine, so every item would land in `AwaitingReview` and the auto-pass path would be dead.

### 9.2 Per-kind validation strategy

| Source kind | Structural | Data | Visual | Auto-pass possible |
|---|---|---|---|---|
| `SsrsRest` / `SsrsSoap` | RDL loads in Bold DOM | source CSV vs dest CSV | Playwright screenshot vs source PNG | Yes (today's path) |
| `LocalRdlFolder` | RDL loads in Bold DOM | — (no source render) | Playwright screenshot only | On structural + render success |
| `CrystalFolder` | RDL loads in Bold DOM + expressions compile | Crystal PDF export vs Bold render, same DB | Ink-F1 image compare (§9.3) | Yes, at the configured thresholds |
| `PowerPointFolder` / `WordFolder` | RDL loads in Bold DOM | n/a | Page-image compare against the source document render | **No** — always `AwaitingReview` in v1 |

### 9.3 Lifting the Crystal validation into the engine

The Crystal console's 8-phase proving loop contains the best validation code in either repository, and it is currently local and ephemeral. Three pieces move into `BoldMigrate.Engine/Validation/`:

- **`ImageComparer`** — ink-based F1 with radius dilation and strip alignment. This is materially better than the current client-side canvas pixel diff for comparing renders across two different rasterizers, and it directly fills the gap where `VisualSimilarity` is hard-coded `null` (`ValidationEngine.cs:205`) and `ValidationVisualSimilarityThreshold`/`ValidationPixelTolerance` are configured but unused.
- **`DesignComparer`** — attribute-level comparison of position, size, font, colour, border, alignment, rotation, text and suppression, **which consults the ledger** so that a mismatch on a property marked `Approximated` is reported as documented rather than as a regression. This is the correct relationship between the ledger and validation and it already exists.
- **`ExpressionValidator`'s bisection** — render with sample data, and if errors persist, bisect the item's expressions by substituting neutral values until the culprit is isolated. This turns "the report failed to render" into "this expression on this textbox failed".

These become engine services with results persisted to `ValidationResult`, not console-local artifacts deleted at the end of the report.

### 9.4 Validation matrix (carried forward from the superseded document)

| Check | Technique | Data needed |
|---|---|---|
| Compile | RDL 2016 XSD plus a Bold DOM load | none |
| Record selection | compare row counts and key sets | same DB and parameters |
| Calculations | compare detail values, group subtotals, grand totals | same DB |
| Pagination | compare page count and header/footer text | rendered PDF |
| Layout | rasterise the PDF, ink-F1 diff, compare text positions | rendered PDF |
| Conditional formatting | compare colour, visibility, font from the PDF text layer | rendered PDF |
| Parameters | run a 2–5 value-set matrix per report | parameter generator |
| Exports | compare PDF and Excel separately | both renderers |

### 9.5 Two existing validation defects to fix

1. **Parameters are always empty.** `ValidationEngine.cs:120` passes `new Dictionary<string,string>()`, so any report with required prompts fails to render on one or both sides. Parameter defaults already extracted at discovery must be supplied, and `VALD-005` must actually be raised when they are insufficient.
2. **Font calibration is a no-op that claims success.** `RunFontCalibrationAsync:47-60` logs `VALD-CALIBRATE` and returns `true` with an honest comment that destination fonts cannot be probed. Either implement a real probe (render a known glyph set on the destination and compare metrics) or delete the method and the `VALD-004`/`VALD-FONT-GAP` codes. A method that always returns success is worse than no method.

---

## 10. UI and UX

### 10.1 Principles

1. **The operator must always be able to answer three questions without reading a log:** what is happening right now, what will happen next, and what did this cost me in fidelity.
2. **Never report success you have not measured.** A stage that no-ops because a lock was held must not return `202 "started"` — which is what happens today.
3. **Resume is visible.** If a run was interrupted, the first thing the operator sees is what survived and what will be repeated (nothing).
4. **Every limitation has a link.** A finding without an article is a bug, not a UI decision.

### 10.2 Step 0 — source selection

A new first screen, before today's Step 1. Six cards: SSRS/PBIRS Server, Local RDL Folder, Crystal Reports Folder, PowerPoint Folder, Word Folder, Resume an Existing Run.

Choosing a converter source shows the **preflight panel** immediately (§4.3): a checklist with pass/warn/fail per probe, the exact remedy text and article link for each failure, and a **Re-check** button. The run cannot start while a blocking probe fails. For Crystal, the panel states the expected throughput honestly: minutes per report, not seconds.

The existing 4-step journey (`app.js:398-403`) becomes 5, with the conversion progress folded into Step 1 for converter sources and skipped entirely for RDL sources.

### 10.3 Live progress — SSE, not polling

Progress today is a `setInterval` calling `GET /runs/{id}/poll` for a flat counts object, plus a separate call for a process-global 500-entry log ring.

Replace with `GET /api/migration/runs/{id}/stream` (Server-Sent Events), emitting:

```
event: item     data: {catalogItemId, path, stage, status, attempt, durationMs, fidelity:{...}}
event: stage    data: {stage, pending, leased, succeeded, failed, skipped, etaSeconds}
event: log      data: {ts, level, code, message}
event: run      data: {status, currentStage, isPaused}
```

The UI gains a **per-item live feed** — a virtualised table of the last N items with their outcome and fidelity counts — alongside the existing aggregate bars. The ETA is a measured rolling median, not a fixed estimate. Polling remains as a documented fallback for environments that break SSE.

### 10.4 The Resume banner

When an interrupted run is found, the console opens on a banner, not on Step 1:

> **This run was interrupted.**
> 4,312 of 5,000 reports are already converted and uploaded. Nothing finished will be repeated.
> 688 remaining · 12 failed and will be retried · 3 need review
> **[Resume]** [View what is left] [Abandon this run]

If credentials were not stored (§5.6) the banner says so and the Resume button opens the credential form first. This is where `SYS-003` surfaces — the code whose message already promises exactly this.

### 10.5 Fidelity report

A new per-report panel and a run-level view, driven by `FidelityFinding`:

- **Run level:** findings grouped by `(Construct, Status)`, sorted by count. "On-demand subreport — 214 reports — Approximated — [article]". This is the operator's estimate of manual work ahead and is exportable as `fidelity.csv`.
- **Report level:** a table of every finding for that report with the source excerpt and the article, beside the existing XML diff and visual comparison tabs. A report with any `Unmapped` or `NoEquivalent` finding cannot be bulk-approved without the operator opening this tab at least once.
- **Marker legend:** when a report contains `[BOLDMIGRATE: ...]` markers, the preview highlights them and links each to its finding.

### 10.6 Cancel, pause, retry

- **Cancel** is a real button wired to the run token (§5.7). Today nothing is cancellable.
- **Pause** persists (`MigrationRun.IsPaused`) and survives a restart.
- **Retry failed** becomes stage-scoped: "Retry 12 failed conversions" / "Retry 3 failed uploads", driven by `WorkItem.Status = Failed` filtered by stage, rather than only the existing `UploadFailed` re-queue.

### 10.7 Accessibility and polish

Carried as requirements, not aspirations: keyboard reachability for every control, visible focus, `aria-live` on progress regions, contrast at WCAG AA against both themes, no colour-only status encoding (every bucket chip carries a glyph), and `prefers-reduced-motion` honoured. All server and user strings continue to pass through `escapeHtml` before `innerHTML` (existing invariant) and all mutating calls through `Api.request()` for CSRF.

---

## 11. Security

Existing invariants are unchanged and continue to be enforced. The following are additions or corrections.

| # | Requirement | Rationale |
|---|---|---|
| S-1 | Conversion workers run with no network access by default; `Conversion.AllowWorkerNetwork` must be explicitly enabled and is logged per run. | A converter has no reason to reach the internet. |
| S-2 | **The `online` designer mode is removed from the shipped product.** | `ReportJob.cs:461-463` currently falls through to uploading the customer's RDL to `https://demos.boldreports.com`. This must never be a fallback. If the capability is retained for developers it requires explicit opt-in plus a consent dialog naming the destination host. |
| S-3 | Database logons move from plaintext `.env` to `ICredentialStore` (§6.8). | `EnvFile.cs:45`. |
| S-4 | `Redactor` is applied in the worker before anything is written. | The Crystal tree has no redaction at all today. |
| S-5 | All XML parsing uses `DtdProcessing.Prohibit` **and** `XmlResolver = null`, including in the converters. | `DataMapper.cs:1508` and `XmlDataFile.cs:45` breach the project's own §3.3 invariant on attacker-supplied data files. |
| S-6 | Uploaded and discovered source files are content-validated, not extension-validated. | `.rpt` must be a valid OLE compound document before it reaches native `crpe32`. |
| S-7 | Child processes are started with `ProcessStartInfo.ArgumentList`, never string concatenation. | `ChartTemplateRecovery.cs:48`, `CrossTabRecovery.cs:38`, `GroupNameRecovery.cs:31`, `MapRecovery.cs:60` and `ProcessRunner.Quote:76` build command lines by concatenation. |
| S-8 | The support bundle is redaction-tested, not redaction-assumed. | §14. |
| S-9 | `CreatedBy` is a real identity. | Hard-coded `"Administrator"` (`MigrationOrchestrator.cs:143`) makes every approval unattributable — unacceptable in an audit trail the customer relies on at cutover. |
| S-10 | Secret-scanning and licence gates run in CI. | Ported from `scripts/check-syncfusion-license.sh` (§12). |

---

## 12. The engineering harness

### 12.1 What is adopted

Bold Reports Migrate already has the right *shape*: `.agents/agents/` (5 specialist profiles plus a master orchestrator) and `.agents/skills/` (5 skills), plus CI that enforces repository invariants. The additions come from `converter-utilities/.agent/`, which has the enforcement layer this repository lacks.

| Adopted | From | Why |
|---|---|---|
| **Gates as CI jobs with evidence artifacts** | `.agent/harness.yaml` + `harness.py` | The concept is right; the bespoke Python control plane is not needed when `.github/workflows/ci.yml` already exists. Each gate uploads its evidence JSON as a build artifact. |
| **`evidence-before-done`** | `.agent/policies/` | *"An agent's report that work is complete is an assertion. The evidence file is a measurement."* Adopted as the top rule of `AGENTS.md`. |
| **The claim → tool table** | `.agent/instructions.md` | Adopted verbatim into `AGENTS.md`, extended with this project's gates. Including the escape hatch: no gate covers the claim → add a gate, or write it `UNVERIFIED`. |
| **Defect catalogue D1–D27** | `.agent/catalogs/defects-converters.md` | Becomes `docs/defect-catalogue.md`, extended with Bold Reports Migrate's own classes (deferred flush, uncatalogued event code, missing correlation id, silent drop, direct `State` assignment). The security-and-qa reviewer agent works from it. |
| **`check-syncfusion-license.sh`, `check-syncfusion-versions.sh`** | `scripts/` | Ported as CI jobs. They catch a customer-visible incident class (watermarked output, a committed paid key, HintPath drift) that no reviewer reliably catches. |
| **Ratchet test floors** | `FormulaPairTests` | *"Raise when a change improves them; never lower. Never re-baseline from current output."* Applied to the golden corpus (§14.3). |
| **The owning-agent pattern** | `.claude/agents/crystal-rdl-engineer.md` | A per-source agent carrying the architecture map, a known-issues work queue, hard boundaries and a fixed reporting contract. Added as `.agents/agents/crystal-source-engineer.md` and `office-source-engineer.md`. |
| **`notEmitted:`** | `.agent/harness.yaml` | A documented list of gates deliberately not created, with reasons. Prevents both cargo-culted gates and silent omissions, and doubles as the roadmap. |
| **`.editorconfig` as a justified suppression list** | `rpt-to-rdl/.editorconfig` | Every disabled analyzer rule carries a one-line reason; the security, disposal, culture and async escalation set stays on. |

### 12.2 What is deliberately not adopted

| Not adopted | Reason |
|---|---|
| The four-artifact OpenSpec ceremony (proposal + design + tasks + delta spec) | Demonstrably abandoned in the source repository (§2.5). Replaced by one change document with **Why / What / Tasks**, plus the `#### Scenario: WHEN/THEN` syntax where a requirement is genuinely testable — that syntax is worth keeping because it forces acceptance criteria to be observable. |
| The eight vendored OpenSpec prompt/skill files | 45 KB of generic boilerplate with no project knowledge, one of which points at a skill that does not exist. **Deleted from `converters/rpt-to-rdl/.github/`.** |
| The bespoke `harness.py` / `task.py` control plane, `harness.lock`, tier model L0–L3 | Build-your-own-project-management cost. Its own symptoms are visible in the source repo: a `harness-selftest` gate that exists only because harness bugs silently disabled the evidence chain, and a task completing with "6/9 gates pass" and two checks run by hand outside the evidence record. CI is the right host. |
| 22 policies, 15 workflows, 13 templates, 13 agent roles | Trimmed to the ~8 policies that have a gate behind them. A policy with no enforcement is prose. |

### 12.3 The gate set

| Gate | Blocking | Threshold |
|---|---|---|
| `build` | yes | 0 errors, Windows + Linux |
| `test` | yes | 0 failures, all projects |
| `rules-have-articles` | yes | existing — every compatibility rule has a non-empty `article` |
| `boldreports-version-parity` | yes | existing — NuGet version matches the CDN script/CSS version |
| `no-inline-handlers` | yes | existing |
| **`event-codes-catalogued`** | yes | every emitted code exists in `EventCodes` (§6.3) |
| **`correlation-id-required`** | yes | no `MigrationLogger.Log` call omits `correlationId` (§6.1) |
| **`no-deferred-flush`** | yes | no store write deferred past a catalog-item loop (§5.3) |
| **`no-silent-drop`** | yes | golden corpus: findings count == extraction leaf count (§7.3) |
| **`state-machine-only`** | yes | no direct assignment to `ReportRecord.State` outside `ReportStateMachine` — catches the existing violation at `MigrationOrchestrator.cs:451` |
| **`secrets-diff`** | yes | 0 secrets in the diff |
| **`licence-integrity`** | yes | ported `check-syncfusion-license.sh` |
| **`version-lock`** | yes | ported `check-syncfusion-versions.sh` |
| **`fidelity-ratchet`** | yes | golden-corpus mapped-rate ≥ the recorded floor; raise only |
| **`resume-contract`** | yes | the crash-resume suite passes (§14.2) |
| **`docs-current`** | yes | §2.4 D-2 |
| `analyzers` | yes | 0 errors on the diff |
| `vulnerable-packages` | no (report) | 0 high severity |

**`notEmitted`** (deliberately absent, with reasons): no mutation-testing gate (no behavioural baseline yet to mutate against); no performance gate (no stable corpus timing, and a gate that fails on unmodified code teaches everyone to ignore gates); no coverage-percentage gate (the `characterization` requirement — every task touching production source adds a test — is the better instrument at this maturity).

---

## 13. Delivery plan

Phases are sequential; within a phase, workstreams are parallel. Estimates are person-weeks for an engineer who knows the codebase, as a low–high range, and **assume AI-assisted development**, consistent with the existing programme analysis.

### Phase 0 — Durability foundation (no new sources) — **8–12 pw**

The entire phase delivers value to the *existing* SSRS product and is the prerequisite for everything else.

| WP | Work | pw |
|---|---|---|
| 0.1 | `WorkItem` table, repository, atomic claim/lease, `DurableScheduler` | 2–3 |
| 0.2 | Incremental discovery flush + discovery cursor | 1–1.5 |
| 0.3 | `ResumeCoordinator`; delete the `Uploading→Validated` reset; reset stranded `Validating`; persist `IsPaused`; raise `SYS-003` | 1.5–2 |
| 0.4 | Two-phase `UploadIntent`; make `IdempotencyKey` load-bearing; emit `UPLD-DUPLICATE`; `Reconcile` policy | 1.5–2 |
| 0.5 | Cancellation, graceful drain, `IHostApplicationLifetime` wiring | 1–1.5 |
| 0.6 | Logging v2: per-run files, mandatory correlation id, retention sweep, `SYS-005` | 1–1.5 |
| 0.7 | CI gates: `event-codes-catalogued`, `correlation-id-required`, `no-deferred-flush`, `state-machine-only`, `resume-contract` | 1–1.5 |
| 0.8 | Crash-resume test suite (§14.2) | 1–1.5 |

**Exit criteria:** a 1,000-item run killed with `SIGKILL` at each of six stage boundaries resumes with zero repeated work and zero destination duplicates, proven by an automated test, five times consecutively.

### Phase 1 — Source abstraction + local RDL folder — **4–6 pw**

`SourceKind`, `SourceDescriptor`, `ISourceAdapterProvider` registry, `SourceCapabilities`, the pass-through `Convert` stage, `LocalFolderSourceAdapter`, deletion of `LocalFolderMigrationService`'s upload half, run exports (§6.5), Step 0 UI, SSE progress feed.

**Exit criteria:** a local RDL folder migrates through the full pipeline with state machine, retry, resume, validation and audit — capabilities the current local-folder tool has none of.

### Phase 2 — Crystal source — **10–14 pw**

Worker protocol and host, `BoldMigrate.Workers.Crystal` (x86 + x64), preflight, `CrystalFolderSourceAdapter`, `FidelityFinding` plumbing end to end, RDL markers, ledger UI, Crystal-scoped compatibility rules, and the `no-silent-drop` gate.

Includes the Crystal-side corrections that block productisation: async stream draining in the four recovery paths; `Environment.Exit`/`ReadKey` removal; redaction; `AsyncLocal` for the report name; `Interlocked` counters; the `Pipeline.cs:134` tautology; the bitness diagnostic; `hasLinkedTables`; XXE hardening; OLE content validation.

**Exit criteria:** the golden corpus converts end to end with a published mapped-rate floor, zero unrecorded drops, and a resume test over a 500-report Crystal batch.

### Phase 3 — Fidelity and validation depth — **8–12 pw**

`ImageComparer`, `DesignComparer` (ledger-aware), `ExpressionValidator` bisection moved into the engine; real `VisualSimilarity`; parameter supply in validation; the font-calibration decision; generated limitations documentation (§7.4); support bundle v2; metrics exporter.

### Phase 4 — PowerPoint and Word — **6–10 pw**

`BoldMigrate.Workers.Office`, fidelity model for slide and document constructs, `AwaitingReview`-always policy, and the upstream defect fixes (`D14`, `D15`, `D20`, `D22`).

### Phase 5 — Packaging and release — **5–8 pw**

Installer (MSI/MSIX) with the build-output contract asserted in the build script, per-user writable data/log locations, licence activation, offline mode, the Crystal prerequisite installer check, container image for RDL-only sources, upgrade path, and the help-site documentation set.

**Total: 41–62 person-weeks.** With two engineers that is roughly **5–7 calendar months**, including integration and contingency. This is consistent with the 36–54 pw estimate in the superseded programme analysis, which covered a narrower scope (Crystal fidelity only, no durability layer, no multi-source abstraction, no packaging).

### 13.1 Success metrics

Measured per release against the golden corpus, published in the release notes.

| Metric | Source | Target |
|---|---|---|
| **Resume correctness** | crash-resume suite | **100%** — zero repeated work, zero duplicates, 5/5 runs at each of 6 kill points |
| **Items dropped without a finding** | `no-silent-drop` gate | **0** |
| Reports passing validation with no manual edit | validation stage | 85–90% for supported classes |
| Critical data discrepancies in approved reports | data comparer | 0 unexplained |
| Formula translation accuracy | `FormulaPairTests` ratchet | baseline **154/230 = 67%** → ≥ 90% |
| Extraction-layer coverage | runtime corpus (nightly) | 0 today → ≥ 20 real `.rpt` files |
| Ledger mapped rate | golden corpus | published floor, raised only |
| Uncatalogued event codes | CI gate | **0** (today: 14) |
| Log lines without a correlation id | CI gate | **0** (today: all) |
| Mean time to a support answer | support bundle completeness | bundle alone sufficient in ≥ 90% of cases |

The 67% figure is the only measured conversion number that exists in either repository. It is cited here so that every future claim is a delta against something real rather than a new assertion.

---

## 14. Test strategy

Current coverage is ~106 tests with **zero** for the orchestrator, crash/resume, the repository, the schema guards, retry/backoff or conflict policy. That is the gap to close first.

### 14.1 Unit and integration

- `WorkItemRepository`: atomic claim under contention (N threads, one winner), lease expiry, attempt accounting, ordering.
- `ResumeCoordinator`: every transient state, every stage boundary.
- `UploadIntent` reconcile: `Intended` + destination-has-it → `Confirmed` + `UPLD-DUPLICATE`, no second create.
- `MigrationStoreRepository` + `MigrationDbContext` against a real temp SQLite file, including the `pragma_table_info` guards and the destructive `ValidationResults` rebuild path (untested and destructive today).
- `TransformEngine` v2 rules: `appliesTo` scoping, data-driven `featureTag`, malformed-XPath → `XFRM-RULE-ERROR` not silence, all-matching-rules retention.
- Worker protocol: malformed line, truncated stream, worker crash mid-stream, timeout, **and a regression test for the stdout/stderr deadlock** — a worker that writes 1 MB to stderr while the host reads stdout must not hang.
- `Redactor` applied at the worker boundary, with the existing pattern suite plus connection strings in native Crystal error text.

### 14.2 The crash-resume suite (the P3 contract)

An integration harness that runs a seeded 1,000-item migration against a stub destination, kills the host process with `SIGKILL`/`Process.Kill` at each of six points — mid-discovery, mid-convert, mid-transform, mid-validate, mid-upload-before-confirm, mid-upload-after-confirm-before-commit — restarts it, and asserts:

1. No work item is executed twice (every `Succeeded` item has exactly one success record).
2. No destination item is created twice.
3. The run reaches the same terminal state as an uninterrupted run.
4. `SYS-003` is raised with correct counts.
5. Total work performed ≤ uninterrupted work + one item per kill point.

This suite is the `resume-contract` CI gate. **It is the single most important test in the product**, because P3 is the promise the `ErrorCatalogue` already makes to the customer in `SYS-002` and `SYS-003`.

### 14.3 Golden corpus

**Measured, not assumed:** `converters/rpt-to-rdl/tests/CrystalReportToSSRSConverterEngine.Tests/Fixtures/` holds **7 fixture folders**, each containing a `.report.xml` (extraction output) plus a `golden/` RDL. **Zero `.rpt` files are tracked in either repository.**

Two consequences, and the second is the more serious:

1. The golden-file mechanism is sound and is the right model to extend — it allows mapping to be tested without a Crystal runtime, which is exactly what CI needs.
2. Because the inputs are extraction XML rather than `.rpt`, **the extraction layer itself is untested end to end.** `ReportExtractor`, `CrystalRuntime` GAC resolution, the STA/bitness path and the four recovery child processes have no automated coverage at all. A regression there is invisible to CI and visible only on a customer machine.

The plan therefore needs two corpora, not one:

- **Golden corpus (CI, no Crystal runtime):** grow from 7 to **≥ 60** `.report.xml` + expected-RDL + expected-`FidelityFinding` sets, covering each mapped construct class.
- **Runtime corpus (nightly, Windows agent with the Crystal runtime):** **≥ 20 real `.rpt` files** exercising extraction, the recovery children and the worker protocol. Sourced as anonymised customer-like reports by Product and Support (this is risk R3, §15), stored outside the main repository if licensing requires.
- Each sample is pinned with an expected `FidelityFinding` set and an expected mapped rate.
- The `fidelity-ratchet` gate fails on any decrease. Re-baselining is per-case and by hand; **never regenerate the baseline from current output** — the rule carried over verbatim from the Crystal `AGENTS.md`, because many existing `formula_pairs.json` expectations predate the current emitter.
- Equivalent corpora for `.rdl`, `.pptx`, `.docx` at their respective phases.

### 14.4 Security tests

Path traversal on every folder source; OLE content validation rejecting a renamed file; XXE against each parser including the converters'; support-bundle redaction (seed known secrets, assert none appear); CSRF and access-token enforcement on the new endpoints; worker network isolation.

---

## 15. Risks and open decisions

| # | Risk or decision | Impact | Owner / mitigation |
|---|---|---|---|
| **R1** | **AI assistant data policy.** `tools/AiAssistant` sends report definitions, RDL and snapshots to Anthropic. Customer report metadata must not reach an unapproved service. | Blocks shipping any AI feature | **Product + Legal.** Until resolved, the AI assistant is excluded from the installer. Non-negotiable. |
| **R2** | **Crystal runtime dependency on customer machines.** Windows-only, bitness-specific MSI, GAC-resolved. | Limits deployment; container story is RDL-only | Preflight (§4.3) with exact remedies; document plainly; consider shipping a prerequisite bundle if SAP licensing permits. |
| **R3** | **No benchmark corpus and no extraction coverage.** 7 golden fixtures, **zero tracked `.rpt` files**, so extraction, the Crystal runtime path and the four recovery children have no automated coverage. | Without it, no fidelity metric exists and §13.1 is unmeasurable | **Product + Support** source anonymised reports. This is the top non-engineering blocker. |
| **R4** | **Same-data rendering.** The DB password is never emitted; both sides need credentials to compare data. | Caps validation accuracy for Crystal | Least-privilege read-only test logins via `ICredentialStore`; otherwise structural + visual validation only, stated in the UI. |
| **R5** | **Bold Reports destination API is probed, not contracted.** 3–5 candidate URLs per operation. | Brittle and slow against unfamiliar deployments | Obtain a versioned API contract from the Bold Reports team; keep probing as a fallback that logs which URL won. |
| **R6** | **Throughput expectations.** Crystal conversion is minutes per report and parallelism is capped by the native engine. | Customer disappointment on large estates | Measured rolling ETA; preflight states it; no fixed throughput claim in marketing. |
| **R7** | **Default changes are behaviour changes.** `KeepEvidence`, `DeleteOnClose`, `CredentialMode`. | Disk usage and security posture shift | Three ADRs; migration notes; the settings page shows current disk usage and the retention policy. |
| **R8** | **Scope.** This is 41–62 pw. | Phases 2–5 may be deferred | Phase 0 stands alone and improves the shipping SSRS product. It is worth doing even if Crystal is deferred. |

### Open decisions requiring a named owner

| # | Decision | Needed by |
|---|---|---|
| OD-1 | Approve `CredentialMode.DpapiLocal` as the default (§5.6) | Phase 0 |
| OD-2 | Approve `KeepEvidence=true` and `DeleteOnClose=false` (§6.4) | Phase 0 |
| OD-3 | Confirm `converters/` is vendored permanently here, or re-linked to `converter-utilities` as a submodule | Phase 2 start |
| OD-4 | Font calibration: implement or delete (§9.5) | Phase 3 |
| OD-5 | Is PowerPoint/Word a *report migration* or a *layout starting point*? Determines what the documentation may promise | Phase 4 |
| OD-6 | Does `Conversion.MarkerStyle = None` ship at all? (§7.2) | Phase 2 |

---

## 16. Acceptance criteria

The programme is complete when all of the following are measured, not asserted.

| # | Criterion | Evidence |
|---|---|---|
| A1 | A 5,000-item run killed at any stage boundary resumes with zero repeated work and zero destination duplicates | `resume-contract` gate, 5/5 at 6 kill points |
| A2 | Every emitted event code is catalogued | `event-codes-catalogued` gate |
| A3 | Every log line carries a run id, item id and correlation id | `correlation-id-required` gate + bundle inspection |
| A4 | Every source construct produces a finding; none is dropped silently | `no-silent-drop` gate |
| A5 | Every `NoEquivalent`/`Unmapped` finding has an article URL | loader invariant, extended |
| A6 | The published limitations page is generated from the ledger | release artifact diff (`what-changed.md`) |
| A7 | A support bundle alone is sufficient to diagnose a failed run | bundle contents test + support sign-off on 10 real cases |
| A8 | No secret appears in any log, bundle or export | redaction test with seeded secrets |
| A9 | Crystal, local RDL and SSRS sources share one pipeline, one state machine, one audit trail | architecture test asserting no second upload path exists |
| A10 | The formula ratchet is ≥ 90% and has never been lowered | `fidelity-ratchet` gate history |

---

## Appendix A — Schema changes

New tables:

| Table | Key columns |
|---|---|
| `WorkItems` | `Id`, `RunId`, `CatalogItemId`, `Stage`, `Status`, `Attempt`, `MaxAttempts`, `LeaseOwner`, `LeaseExpiresUtc`, `InputHash`, `OutputHash`, `ErrorCode`, `ErrorDetail`, `CorrelationId`, `Sequence`, `CreatedUtc`, `StartedUtc`, `CompletedUtc` |
| `UploadIntents` | `Id`, `CatalogItemId`, `IdempotencyKey`, `State`, `DestinationPath`, `DestinationItemId`, `ContentHash`, `StartedUtc`, `CompletedUtc` |
| `FidelityFindings` | `Id`, `RunId`, `CatalogItemId`, `Path`, `Construct`, `Status`, `Detail`, `ArticleUrl`, `SourceExcerpt` |
| `ConversionArtifacts` | `Id`, `RunId`, `CatalogItemId`, `Kind`, `RelativePath`, `SizeBytes`, `CreatedUtc` |

New columns:

| Table | Column |
|---|---|
| `MigrationRuns` | `SourceKind`, `SourceFolderPath`, `IsPaused`, `DiscoveryCursor`, `ResumedCount`, `CancelledUtc` |
| `CatalogItems` | `SourceFormat`, `SourceContentHash`, `ConvertedRelativePath` |
| `ReportRecords` | `BlockReasonCodes` (JSON), `BlockMessage`, `BlockArticleUrl`, `FidelityMapped`, `FidelityApproximated`, `FidelityNoEquivalent`, `FidelityUnmapped` |

Indexes: `WorkItems(RunId, Stage, Status, Sequence)`, `WorkItems(LeaseExpiresUtc)` filtered on `Status='Leased'`, `UploadIntents(IdempotencyKey)` **unique**, `FidelityFindings(CatalogItemId)`, `FidelityFindings(Construct, Status)`.

Every one of these requires a matching idempotent `pragma_table_info` guard in `Program.cs`, per the existing invariant §3.7. A unique index on `UploadIntents(IdempotencyKey)` is the database-level backstop for P3 — it makes a duplicate intent impossible rather than merely unlikely, and it is the kind of constraint the existing schema lacks everywhere (all current indexes are non-unique, which is why `Program.cs:194-208` needs a duplicate-sweep at startup).

## Appendix B — New API surface

| Method | Route | Purpose |
|---|---|---|
| `GET` | `/api/sources` | Available source kinds and their capabilities |
| `POST` | `/api/sources/preflight` | Run preflight for a `SourceDescriptor` |
| `POST` | `/api/migration/runs` | Extended with `sourceKind` + `sourceDescriptor` |
| `GET` | `/api/migration/runs/{id}/stream` | SSE live feed (§10.3) |
| `GET` | `/api/migration/runs/{id}/work-items` | Durable queue, filterable by stage and status |
| `POST` | `/api/migration/runs/{id}/resume` | Explicit resume |
| `POST` | `/api/migration/runs/{id}/cancel` | Cancel |
| `POST` | `/api/migration/runs/{id}/retry?stage=Convert` | Stage-scoped retry |
| `POST` | `/api/migration/runs/{id}/reclassify` | Re-run transform with current rules (unblocks `Blocked`) |
| `GET` | `/api/migration/runs/{id}/fidelity` | Run-level findings, grouped |
| `GET` | `/api/migration/runs/{id}/reports/{rid}/fidelity` | Per-report findings |
| `GET` | `/api/migration/runs/{id}/exports/{name}` | `inventory.csv`, `item-results.json`, `fidelity.csv`, … |
| `GET` | `/metrics` | Prometheus (token-gated) |

All mutating routes carry CSRF via `Api.request()` and honour `ApiAccessToken`, per existing invariants.
