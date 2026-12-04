# ADR-004: Out-of-Process Crystal Reports (.rpt) Worker, Local-Only Snapshots, Opt-In AI Repair, and Env-Injected Secrets

## Status
Accepted (Implemented under `src/` and `tests/`, replacing the former standalone `converters/rpt-to-rdl/` prototype)

## Date
2026-12-02

## Context
Integrating SAP Crystal Reports (`.rpt`) conversion and 8-phase visual/fidelity proving into Bold Reports Migrate (`BoldMigrate.Api` / `BoldMigrate.Engine` on `net10.0`) introduced four architectural constraints:

1. **Runtime, COM/STA, and Bitness Incompatibility with `.NET 10`:**
   - SAP Crystal Reports Runtime (`CRRuntime` 13.0.x, `crpe32.dll`, `CrystalDecisions.*`, RAS `ClientDoc`) targets Windows `.NET Framework 4.x`, depends on CLR v2 mixed-mode assembly activation (`useLegacyV2RuntimeActivationPolicy="true"`), and requires dedicated STA threads for native COM print-engine calls.
   - Customer workstations and servers install either 64-bit (`CRRuntime_64bit`) or 32-bit (`CRRuntime_32bit`) Crystal runtimes. Loading native `crpe32.dll` across mismatched bitness fails at runtime, and native memory leaks or access violations in CRPE must not crash the ASP.NET Core migration console host.
2. **Cross-Platform Host Preservation:**
   - Bold Reports Migrate's SSRS, Local RDL Folder, Playwright validation, and Docker Linux workflows must continue building and running cleanly on `net10.0` across Windows and Linux, degrading gracefully on Linux when `.rpt` conversion is requested (`CRY-001` preflight failure instead of host startup failure).
3. **Zero Unsolicited Data Egress:**
   - Customer `.rpt` files frequently contain proprietary layouts, business formulas, and schema metadata. Earlier prototype code fell back to uploading RDL definitions to `demos.boldreports.com` (`designerMode = "online"`), which violates enterprise on-premises privacy expectations.
4. **Secret Isolation Across Process Boundaries:**
   - Bold Reports licensing (`BOLD_LICENSE_KEY`), database logon credentials (`RPTTORDL_DB_LOGONS`), and optional AI keys (`ANTHROPIC_API_KEY`) cannot be written to SQLite, CLI command lines (visible via process lists), or plaintext worker temp files.

## Decision

### 1. Out-of-Process `net48` Dual-Bitness Worker & `netstandard2.0` Protocol
Run all `.rpt` preflight probing, CRPE/RAS extraction, conversion, and 8-phase proving out-of-process behind a narrow stdin/stdout JSON-line IPC boundary:

- **`src/BoldMigrate.Workers.Protocol` (`netstandard2.0`):** Zero-dependency shared contract defining `CrystalWorkerRequest` (`Protocol = 1`, `"preflight"` | `"convert"`), `CrystalWorkerEvent` (`progress`, `phase`, `finding`, `log`, `artifact`, `result`, `error`), `CrystalWorkerOptions`, `CrystalPreflightReport`, `CrystalWorkerResultDto`, `CrystalWorkerFindingDto`, and `CrystalWorkerArtifactDto`.
- **`src/BoldMigrate.Workers.Crystal` (`net48`, `<Platforms>x64;x86</Platforms>`):** Dual-architecture console worker invoked with `--worker` (`BoldMigrate.Workers.Crystal.exe` for `x64`, `BoldMigrate.Workers.Crystal.x86.exe` for `x86`, with `App.config` / `App.x86.config` enabling legacy v2 runtime activation and corrupted state exception handling). `CrystalPreflightService` probes with the primary executable and automatically re-probes with the `x86` worker when GAC probing detects a 32-bit Crystal runtime.
- **`src/BoldMigrate.Crystal.Engine` (`net48` + `Microsoft.NETFramework.ReferenceAssemblies.net48`, `OpenMcdf`, `OpenTelemetry`, plus `src/BoldMigrate.Crystal.Assemblies/`):** Houses the semantic Crystal formula compiler, `Pipeline`, exhaustive construct `Ledger` (`MapStatus`), `DesignComparer`, `ImageComparer`, and 8-phase `ReportJob` orchestrator.
- **`src/BoldMigrate.Crystal.Tools/`:** Specialized external child tools deployed alongside the worker under `Dependencies/tools/`:
  - `CrystalPreview` (`net48`, `x64`/`x86`, GAC Crystal references) — STA preview renderer emitting `2-crystal-preview.pdf` and rasterized page PNGs.
  - `BoldRender` (`net48`, `x64`/`x86`, WPF + Syncfusion `20.2.0.36` + `BoldReports.WPF.dll`) — local RDL expression validator and preview renderer.
  - `BoldDesignerHost` (`net8.0`, `BoldReports.Net.Core` `15.1.12`) — headless Edge/Chrome local Bold Reports Designer & Viewer snapshot host.
  - `AiAssistant` (`net8.0`, `Anthropic` `13.3.0`) — isolated AI repair helper (`RptToRdlAi.exe`).

`BoldMigrate.Api.csproj` includes a `CopyCrystalWorkerIfBuilt` build target copying worker artifacts into `<AppBase>/crystal-worker/`, while `CrystalWorkerLocator` resolves `BOLDMIGRATE_CRYSTAL_WORKER_DIR`, `<AppBase>/crystal-worker`, or repo build output directories.

### 2. Removal of `demos.boldreports.com` Online Designer Fallback
Eliminate the `"online"` `DesignerMode` option across both the `.NET 10` host and `.NET Framework 4.8` engine:
- `MigrationSettings.NormalizeDesignerMode(...)` accepts only `"auto"`, `"host"`, `"desktop"`, and `"none"` (unknown or `"online"` values normalize to `"auto"`).
- `BoldMigrate.Crystal.Engine.Modules.Settings.NormalizeDesignerMode(...)` explicitly collapses `"online"` and `"none"` to `"none"`.
- Phase 7 snapshots use only local `BoldDesignerHost.exe` (`host`), a locally installed Bold Report Designer executable (`desktop`), or are skipped (`none`). Zero RDL definitions are ever sent to public demo servers.

### 3. Opt-In AI Repair with Regression Rollback
Keep AI-assisted repair strictly opt-in (`Conversion.AiEnabled = false` and `Conversion.AiAttempts = 0` by default) with explicit UI privacy disclosure before keys are saved:
- When enabled by the operator and supplied an Anthropic key, `ReportJob` invokes `RptToRdlAi.exe` (default model `claude-opus-5-5`) with extracted report metadata, generated RDL, and (when `Conversion.AiImages = true`) page-1 comparison snapshots.
- Repair candidates (`AiOverrides`) re-run Phases 4–8 directly on the extraction XML (`ConvertXmlWithResults`) without repeating CRPE extraction, log `CONV-AI-ATTEMPT`, stop after `Conversion.AiStall` non-improving iterations, and roll back any edit whose composite fidelity score is lower than the baseline.

### 4. Child-Process Secret Injection via `ICredentialStore`
Crystal secrets (`LicenseKey`, `IsOfflineKey`, `DatabaseLogonsJson`, `AnthropicApiKey`) follow ADR-003 (`InMemoryCredentialStore`, defaulting to volatile `InMemory` and optionally encrypted under `DpapiLocal`). When `CrystalPreflightService` or `CrystalConversionService` spawns `BoldMigrate.Workers.Crystal[.x86].exe`, `CrystalWorkerEnvHelper.ApplyCredentials` injects `BOLD_LICENSE_KEY`, `BOLD_LICENSE_OFFLINE`, `RPTTORDL_DB_LOGONS`, and `ANTHROPIC_API_KEY` exclusively into `ProcessStartInfo.Environment`. No secrets are placed on CLI arguments, in SQLite, in `settings.json`, or in staging files, and both `CrystalSecretRedactor` and `Redactor` scrub stderr, worker logs, and exported CSV/JSON/bundle artifacts.

## Alternatives Considered
1. **In-process COM / `net48` Bridge or Single-Process Porting to `net10.0`:** SAP `CrystalDecisions.*` and `crpe32.dll` are closed-source `net4x`/native Windows binaries that cannot execute inside `.NET 10` CoreCLR and fail cross-bitness when the host process bitness differs from the installed `CRRuntime`.
2. **HTTP Sidecar Microservice:** Running a persistent localhost HTTP service for Crystal workers would add port allocation, auth/CSRF surface area, and lifecycle race conditions compared to stdin/stdout process invocation scoped per report (`ReportJob`).
3. **Passing Keys on Command Line or Temp Config Files:** Rejected because command lines are inspectable via OS process tables and temp files risk leftover secrets on crash.

## Consequences
- **Process Fault & Bitness Isolation:** A CRPE crash or out-of-memory error terminates only the per-report child worker (`CONV-FAIL` / `CONV-TIMEOUT`), never `BoldMigrate.Api`, and a single host deployment supports both `x86` and `x64` SAP Crystal runtimes dynamically.
- **Zero Unsolicited Egress:** Default Crystal conversions run 100% offline/on-premises once a local or offline Bold Reports license key is configured.
- **Build & Windows Host Constraint:** Windows builds compile all 11 solution projects plus `-p:Platform=x86` for `Workers.Crystal`, `BoldRender`, and `CrystalPreview`; Linux/Docker builds run all `net10.0` SSRS/RDL/UI features while surfacing `CRY-001` cleanly for `.rpt` preflight/conversion.
