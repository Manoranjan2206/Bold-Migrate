# ADR-007: Out-of-Process `net10.0` Word and PowerPoint Converter Workers with Linked Converter Sources

## Status
Updated — Originally implemented as separate `--worker` executables linked against `converters/`, now consolidated into `src/BoldMigrate.Workers.Word/`, `src/BoldMigrate.Workers.Ppt/`, `src/BoldMigrate.Workers.Office.Shared/`, and `src/BoldMigrate.Engine/Conversion/OfficePluginLoadContext.cs` as isolated in-process `AssemblyLoadContext` class libraries (and `converters/` was removed).

## Date
2026-12-04

## Context
`converters/word-to-rdl/` and `converters/ppt-to-rdl/` were two standalone, separately-validated converters that turned Microsoft Word documents and PowerPoint decks into Bold Reports RDL. Both needed to become first-class Bold Migrate source kinds — appearing in the SPA workflow chooser and flowing through the same 3-step studio (intake → assess → publish) as SSRS, Local RDL and Crystal Reports — without regressing their conversion behaviour.

Three constraints shaped the design:

1. **Mutually Incompatible Syncfusion Assembly Versions.**
   `word-to-rdl` ships and is validated against `Syncfusion.Compression.Portable` / `Syncfusion.DocIO.Portable` `16.1200.0.24` plus `BoldReports.Wpf` `5.3460`. `ppt-to-rdl` is validated against Syncfusion `28.2.3` / `100.2451.1.1` plus `BoldReports.Web` `8.1462`. The two assembly sets cannot be loaded into one CLR process: the simple names collide and the RDL DOM types differ. `BoldReports.Web` is additionally a `net48` ASP.NET assembly that cannot load on `net10.0` at all.

2. **No Behavioural Drift from the Validated Converters.**
   Copying ~7,500 lines of converter source into `src/` would fork them: fixes made in `converters/` would silently stop reaching Bold Migrate, and the reverse. The converters also remain buildable and runnable on their own.

3. **Office Documents Carry No Fidelity Ledger.**
   Neither converter recorded which constructs it mapped, approximated, or dropped. Step 2 of the studio is built around `FidelityFinding` / `MapStatus`, which drives `ReportBucket` and `ReportState`. Without a ledger, Word and PowerPoint runs would reach Step 2 with nothing to review.

## Decision

### 1. One Out-of-Process `net10.0` Worker per Converter
Each converter gets its own console worker, invoked with `--worker` over the same newline-delimited stdin/stdout JSON protocol that ADR-004 established for Crystal:

- **`src/BoldMigrate.Workers.Word/`** → `BoldMigrate.Workers.Word.exe`, referencing the 13 prebuilt DLLs already shipped in `converters/word-to-rdl/Assemblies/` by `HintPath`, plus `SkiaSharp` `2.88.8` and `System.Drawing.Common` `8.0.6`.
- **`src/BoldMigrate.Workers.Ppt/`** → `BoldMigrate.Workers.Ppt.exe`, referencing the matching `Syncfusion.Presentation.Net.Core`, `Syncfusion.PresentationRenderer.Net.Core` and `Syncfusion.XlsIO.Net.Core` `28.2.3` NuGet packages, `BitMiracle.LibTiff.NET` `2.4.649`, and `BoldReports.WPF.dll` / `Bold.Licensing.dll` from `src/BoldMigrate.Crystal.Assemblies/`.

Running them as separate processes is what makes the version conflict a non-issue: each worker loads only its own converter's assembly set, and a converter fault terminates one short-lived child process rather than `BoldMigrate.Api`.

### 2. Converter Sources Compiled in Place, Never Copied
Both worker projects pull the converter sources in with linked `<Compile Include="..\..\converters\...\*.cs" Link="..."/>` items rather than copying them. `converters/` stays the single source of truth, the workers automatically pick up converter fixes, and — because the sources compile into the worker assembly — the worker shell can reach the converters' `internal` types without widening their visibility.

Only two surgical, `#if NETFRAMEWORK`-guarded edits were made to `converters/ppt-to-rdl/PPTRDLConverter/RDLHelper.cs`: the `Syncfusion.XPS` / `BoldReports.Data` usings and the `workbook.SaveAs(filePath)` call are kept for the legacy MVC build, while the `net10.0` worker compiles against the portable assemblies and saves through a `FileStream`. The legacy MVC build is byte-for-byte unchanged, and nothing under `Assemblies/`, `Properties/` or `Uploads/` was touched.

### 3. A Shared `netstandard2.0` Protocol and a Shared Worker Shell
- **`src/BoldMigrate.Workers.Protocol/`** gains `OfficeWorkerRequest` (`Protocol = 1`, `"convert"` | `"probe"`), `OfficeWorkerEvent` (`phase`, `log`, `finding`, `result`, `error`), `OfficeWorkerResultDto` and `OfficeWorkerFindingDto`, alongside the existing Crystal DTOs. Still zero dependencies.
- **`src/BoldMigrate.Workers.Office.Shared/`** is a source-only folder (no `.csproj`) linked into both workers, holding `OfficeWorkerShell` (argument and path validation, rate computation, verdict derivation, failure frames), `OfficeWorkerContext` (finding/output collection and event emission), `OfficeMapStatus` / `OfficeErrorCodes`, and `OfficeSecretRedactor`.

`OfficeWorkerShell` redirects `Console.Out` to stderr before invoking converter code, so stdout carries only protocol frames no matter what the vendored converters print.

### 4. A Fidelity Ledger Synthesized by Document Inspection
Each worker walks its own document model before conversion and emits one `OfficeWorkerFindingDto` per construct:

- `WordFidelityInspector` walks `WordDocument.Sections`, `HeadersFooters` and `ICompositeEntity.ChildEntities`, classifying by `EntityType` (Table / Picture / TextBox / Hyperlink → `Mapped`; AutoShape / Shape / GroupShape / Chart / Field → `Approximated`; form fields / OLE objects / footnotes / `WMath` → `NoEquivalent`; comments and bookmarks → `NotApplicable`).
- `PptFidelityInspector` walks `IPresentation.Slides` and `IShapes`, recursing into `IGroupShape`, classifying by `SlideItemType`, and emitting a transition finding only when `slide.SlideTransition.TransitionEffect != TransitionEffect.None`.

`OfficeConversionService` persists these as `FidelityFinding` rows and derives `ReportBucket` / `ReportState` through `ReportStateMachine` exactly as `CrystalConversionService` does, so Step 2's ledger, triage, re-check and export package work unchanged for Office runs.

### 5. Shared "Converted Run" Behaviour in the Host and SPA
`SourceKindExtensions` (`IsCrystal()`, `IsOffice()`, `IsConverted()`) and the SPA's `isConvertedRun()` separate behaviour that belongs to *any* converted source — the fidelity ledger, reclassification, the export package, the absence of an SSRS shim or delta sync — from behaviour that depends on Crystal-only artifacts (design/preview proof pairs, Crystal evidence). The export package is shared; `CrystalExportService` names the summary document after the run's actual source kind.

## Alternatives Considered
1. **One worker for both converters, with assembly-load-context isolation.** `AssemblyLoadContext` can host two Syncfusion versions, but the converters resolve types across the boundary (RDL DOM objects cross from converter code into the shell) and `BoldReports.Web` is a `net48` assembly that will not load on `net10.0` under any context. Two processes remove the problem instead of managing it.
2. **Upgrading `word-to-rdl` to the Syncfusion `28.x` line so both converters share one assembly set.** This would re-validate a converter that already works, for no user-visible gain, and `converters/word-to-rdl/AGENTS.md` forbids bumping its TFMs or assembly set without an explicit ask.
3. **In-process conversion for Word only (whose DLLs are managed and portable).** It would still pin `BoldReports.Wpf` `5.x` into the API host's load context, constraining the host's own `BoldReports.*` `15.1.17` dependency. Rejected for host-stability parity with Crystal.
4. **Copying the converter sources into `src/`.** Rejected: it forks two validated codebases on day one.

## Consequences
- **Fault and Version Isolation:** A Syncfusion exception or runaway conversion kills one child process (`OFC-003` / timeout), never the API host, and each converter keeps its own validated assembly set.
- **Single Source of Truth:** `converters/word-to-rdl/` and `converters/ppt-to-rdl/` remain independently buildable and are the only copy of the converter logic.
- **New Deployment Artifacts:** `BoldMigrate.Workers.Word.exe` and `BoldMigrate.Workers.Ppt.exe` must be deployed alongside the host. `OfficeWorkerLocator` resolves `BOLDMIGRATE_OFFICE_WORKER_DIR`, `<AppBase>/office-workers`, `<AppBase>`, or repo build output; when neither is found the run is blocked with `OFC-004` rather than failing obscurely.
- **No Source Render for Office Runs:** `RenderValidationEngine` returns early for `IsOffice()` runs and `GET .../screenshots/{reportId}/source.png` early-outs, because a `.docx` or `.pptx` has no renderable source snapshot. The Compare modal therefore opens on the Fidelity tab for Office runs and hides the Crystal-only design/preview/evidence tabs.
- **New Error Codes:** `OFC-001` (unreadable document), `OFC-002` (no RDL produced), `OFC-003` (worker fault), `OFC-004` (no worker executable). None reuse an existing `ErrorCatalogue` or `EventCodes` value.
