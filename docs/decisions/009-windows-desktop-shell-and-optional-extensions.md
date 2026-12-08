# ADR-009: Windows Desktop Shell (WPF + WebView2), Per-User App Paths, Session Token, and Optional Data-Source Extensions

## Status
Proposed (no code written; supersedes nothing — the existing `dotnet run` and Linux container deployments are unchanged)

## Date
2026-12-08

## Context
Bold Reports Migrate ships today as an ASP.NET Core host the operator starts from a command line and drives through a browser, plus a Linux container for SSRS, Local RDL, Word and PowerPoint estates. Two product requirements now sit outside that shape:

1. **A Windows desktop product.** Customers migrating an SSRS estate expect an installed application, not a command line and a `localhost` URL. SAP Crystal Reports conversion is Windows-only by construction (ADR-004: `crpe32.dll`, `CRRuntime 13.0.x`, `net48` STA workers), so the container can never be the complete product and a Windows desktop build is where the full feature set eventually lives.

2. **Crystal must ship later than the rest.** The first desktop release covers SSRS/PBIRS, Local RDL folders, Word and PowerPoint. Crystal follows as an add-on. Deleting or `#if`-ing out the Crystal code to achieve this would fork the converted-source pipeline that ADR-007 deliberately unified.

Four constraints shape the design:

1. **The host cannot write next to its own executable.** `SettingsController.ResolveDataDirectory` falls back to `AppContext.BaseDirectory` for `boldmigrate.db`, `settings.json` and the staging root. Under `C:\Program Files\` that location is not writable by a non-administrator, which is the normal case for a migration operator.

2. **A loopback bind is not a security boundary.** `Program.cs` permits a tokenless bind when every listen address is loopback. Any page the operator opens in any browser, and any other process or signed-in user on the same machine (RDS, Citrix, a shared jump box), can reach that port and drive migrations, read staged RDL and bulk-delete reports on the destination server.

3. **Six data-source extensions carry third-party licenses.** Snowflake, MySQL, PostgreSQL, Oracle, Google BigQuery and MongoDB bring components under their own license terms. `Program.cs` currently registers all thirteen `BoldReports.Data.*` extensions unconditionally at startup, which is not a defensible way to distribute license-gated components in an installed product.

4. **The problem is already solved once, in another product.** `report-designer-app` ships Bold Reports Designer as a WPF + WebView2 shell over an in-process Kestrel server, with per-OS app paths, a session token, `ExtensionsInfo.xml`-driven license-gated extensions, and an MSI built by the `@boldreports/build-tasks` gulp pipeline. Inventing a second pattern for the same problem in the same organization would double the maintenance and the support surface.

## Decision

### 1. Split `BoldMigrate.Api` into a Hostable Server Core and Two Entry Points
The top-level statements in `Program.cs` become `BoldMigrateServer.StartAsync(BoldMigrateStartOptions)`, mirroring `ReportDesigner.Server.DesignerServer`:

- Kestrel listens on `IPAddress.Loopback, 0`; the bound address is read back from `IServerAddressesFeature` (the mechanism already used by the startup bind guard) and exposed as `BaseUri`.
- `StartPageUri` carries the session token as a query parameter.
- Both entry points — the existing console host and the new desktop shell — compose the identical service graph, middleware order and SQLite schema guards. There is one wiring path, not two.

`public partial class Program` is retained verbatim: `BoldMigrate.Api.Tests` resolves it through `WebApplicationFactory<Program>`, and that must keep working.

### 2. A Windows Shell Project at `src/BoldMigrate.Desktop/`
WPF on `net10.0-windows` hosting WebView2, matching `app/ReportDesigner/ReportDesigner.csproj`: `UseWPF`, `Platforms=AnyCPU;x64`, `RuntimeIdentifier=win-x64`, `SelfContained` in Release only, `GenerateAssemblyInfo=false`, and `AppendTargetFrameworkToOutputPath=false` / `AppendRuntimeIdentifierToOutputPath=false` so `bin\Release\` is the layout the MSI packs.

The shell starts the server, shows a splash while it starts, navigates WebView2 to `StartPageUri`, and on exit stops Kestrel off the UI thread (blocking the dispatcher on async disposal deadlocks) before cleaning up the instance folder. A single-instance mutex is required: SQLite, the staging root and the singleton `MigrationOrchestrator` all assume one process per data directory.

The shell additionally refuses to close while a run is active (`GET /api/migration/active-run`), drains the orchestrator, and terminates any live Crystal or Office child worker — none of which a browser tab can do, and all of which currently leave a half-finished run behind.

### 3. Per-User App Paths
A `MigrateAppPaths` type modelled on `ReportDesigner.Server.Hosting.AppPaths`:

| Root | Location |
|---|---|
| `DataRoot` | `%LOCALAPPDATA%\BoldReportsMigrate` — `boldmigrate.db`, `settings.json`, `credentials.vault` |
| `StagingRoot` | `%LOCALAPPDATA%\BoldReportsMigrate\staging` |
| `LogsRoot` | `%LOCALAPPDATA%\BoldReportsMigrate\logs` |
| `InstanceRoot` | `%LOCALAPPDATA%\BoldReportsMigrate\app_<pid>` — WebView2 profile and scratch; removed on exit |

`ResolveDataDirectory` gains this branch ahead of its `AppContext.BaseDirectory` fallback. The `/app/data` container branch and an explicit `DatabasePath` both keep precedence, so container and `dotnet run` behaviour is unchanged. Instance folders left by a crashed run are removed at the next start, as the Designer does.

Staging under `%LOCALAPPDATA%` rather than the install directory also means the path-traversal guard in `FileSystemStagingStore` now protects a per-user root, which is the correct blast radius for a desktop product.

### 4. Session Token Replaces the Tokenless Loopback Bind
`SecurityMiddleware` gains the `SessionTokenMiddleware` behaviour: the shell navigates to the start page with `?t=<32 random bytes, hex>`, that request sets an `HttpOnly`, `SameSite=Strict` cookie, and every request without a matching cookie or query token is refused with `403`. The token is generated per launch and never persisted.

This supersedes the `ApiAccessToken` bind guard **for the desktop shell only**. The console host and container keep the existing guard, because an operator-set `ApiAccessToken` is the right control for a deliberately shared instance. The desktop shell is not a shared instance, and a per-launch token is both stronger and invisible to the operator.

The existing double-submit CSRF check and the `X-BoldMigrate-Csrf` contract in `wwwroot/js/api.js` are unchanged; the session token sits in front of them.

**The gate also faces inwards, and that has to be handled deliberately.** This product drives its own HTTP host from inside its own process: `RenderValidationEngine` opens each report in a Playwright browser context, which starts with no cookies and is therefore refused like any other caller. The first symptom was not a `403` anywhere an operator could see — it was every report failing validation with *"the viewer never began rendering within 60s"*, because an empty `403` body simply never sets `data-render-status` and the wait times out. Any future in-process consumer of our own host must be given the cookie the same way: `LoopbackSessionCookie`, registered only when a session token exists, seeded into the browser context with `AddCookiesAsync`. It is deliberately **not** appended to the runner URL as `?t=`, for the reason ADR-005 gives about the Gemini key — that URL is logged once per report.

### 5. Optional Data-Source Extensions Driven by `ExtensionsInfo.xml`
The hard-coded thirteen-entry `ReportConfig.DefaultSettings.RegisterExtensions(...)` call is replaced by the mechanism the Designer already uses:

- **`dataextensions.txt`** lists every provider. At startup only those whose assembly is actually deployed are registered; the rest are logged and skipped. One list serves the base install, the container and any add-on pack.
- **`ExtensionsInfo.xml`** catalogues the six license-gated providers (Snowflake, MySQL, PostgreSQL, Oracle, Google BigQuery, MongoDB) with their license name and URL — the same catalogue file the Designer's installer consumes.
- **The MSI prompts for each license at setup** and copies only the accepted providers, exactly as the Report Designer MSI does.
- **A machine-wide policy file** at `%ProgramData%\BoldReportsMigrate\extensions.json` (`{"approved": ["BoldReports.Data.MySQL"]}`, or `["*"]`) lets an administrator approve providers for every user.

SQL Server, CSV, Excel, Elasticsearch, SSAS, AWS Secrets Manager and Web Data remain unconditional — they carry no separate license gate.

### 6. Crystal Ships as a Separate Add-On MSI, With No Code Removed
The base MSI contains no `net48` binaries. Nothing is deleted or compiled out to achieve this:

- `CopyCrystalWorkerIfBuilt` in `BoldMigrate.Api.csproj` is already `Condition="Exists(...)"`, so a build that skips the `net48` projects produces a Crystal-free layout today.
- `CrystalWorkerLocator` already discovers workers at runtime. In desktop mode discovery is **pinned** to `<InstallDir>\crystal-worker\` (and `<InstallDir>\office-workers\` for Word and PowerPoint), with `BOLDMIGRATE_CRYSTAL_WORKER_DIR` / `BOLDMIGRATE_OFFICE_WORKER_DIR` still honoured as an operator escape hatch.

  Pinning matters: the default locators walk up to seven ancestor directories looking for repository build output, so an app installed anywhere beneath a source tree would silently discover workers nobody deployed, and the console would offer Crystal on one machine and hide it on another for no visible reason. The web host and container keep the ancestor probing, which is what makes `dotnet run` from a checkout work.
- The Crystal controllers, services and `SourceKind` values stay in the build and keep returning `CRY-001 Ready: false` when no worker is present, exactly as the Linux container does today.

The add-on is a nested MSI shipped the way `Client Library\BoldReportsClientLibrary.msi` is shipped inside the Report Designer install. SAP `CRRuntime 13.0.x` remains a customer-installed prerequisite; it is not redistributed.

### 7. A Capability Endpoint So the UI Never Offers What Is Not Installed
`GET /api/capabilities` reports, per source kind, whether its converter is present and whether its prerequisites are met, plus which optional data-source extensions are active. The SPA's `tools-hub-grid` consumes it and hides or badges the Crystal card rather than letting the operator click into a dead end at preflight.

`GET /api/sources` continues to describe every source kind the build knows about. Capability is a separate question from existence, and conflating them would make the endpoint lie about what the software can do once an add-on is installed.

### 8. Shell-Owned File and Folder Dialogs
The `HostProtocol` / `HostMessageHandler` / `IFileDialogs` / `host-bridge.js` pattern from the Designer is adopted for Step 1 intake. `webkitdirectory` upload exists only because a browser cannot name a path; the desktop shell can. A native folder picker returning a real path to the existing `POST .../local-folder/discover` and `.../crystal/discover-folder` routes removes a whole-tree upload from the common case.

`AllowedLocalFolderRoots` is an operator allowlist that makes no sense when the operator *is* the user: in the desktop shell a folder chosen in the native dialog is authorized for that run by the act of choosing it, and `LocalFolderGuard` is applied beneath the chosen root rather than against a configured list. The configured allowlist keeps its current meaning for the console host and the container.

## Alternatives Considered

1. **Electron or Tauri shell.** Adds a Node or Rust toolchain, a second update mechanism and a second signing story to a .NET product line, and diverges from the Designer. WebView2 ships with Windows 10/11 and the shell is a few hundred lines of WPF.

2. **Windows Service plus a browser shortcut.** Simplest to build and needs no WebView2, but the product then still looks like a web app, the operator sees an address bar, and the close-guard, native dialogs and per-launch token all become impossible. Rejected as the primary experience; a service mode remains available later for a genuinely shared instance, which is what `ApiAccessToken` already serves.

3. **Per-user installer requiring no administrator.** Attractive because migration operators are frequently not local administrators, but it diverges from `C:\Program Files\Bold Reports\Report Designer`, cannot use the MSI's license-prompt mechanism, and needs a separate installer toolchain. The runtime concern it addresses is already solved by per-user app paths (decision 3): only setup needs elevation, exactly as for the Designer.

4. **Keeping the current `RegisterExtensions` list and shipping all providers unconditionally.** Simplest, and rejected on licensing grounds: six of the thirteen carry third-party license terms the customer must accept, which is precisely why `ExtensionsInfo.xml` exists.

5. **A `#if DESKTOP` build excluding the Crystal controllers and source kinds.** Produces a smaller base install and a second build configuration that nothing routinely tests, and would fork the `IsConverted()` / `IsCrystal()` split ADR-007 established. Runtime discovery already yields the same user-visible result.

6. **Cross-platform shells (macOS, Linux) in the first release.** The Designer ships all three, and the shared server core could target `net10.0` and `net10.0-windows` the way `ReportDesigner.Server` does. Deferred, not rejected: Crystal is Windows-only, the Linux container already serves the non-Crystal estate, and Mac signing/notarization plus GTK/WebKitGTK work would gate the first release on packaging rather than product.

## Consequences

- **Two supported Windows deployment shapes.** The desktop MSI and the existing `dotnet run` / container host share one server core, one SQLite schema and one SPA. Any change to `Program.cs` wiring must go through `BoldMigrateServer` so both get it.

- **A new content-vendoring obligation.** `wwwroot/index.html` and `wwwroot/preview-runner.html` load jQuery, CodeMirror and four Bold Reports `15.1.17` bundles from `cdnjs.cloudflare.com` and `cdn.boldreports.com`. An installed desktop product must work air-gapped, so these become local files. Invariant 5's CDN-to-NuGet version-parity rule becomes a local-file-to-NuGet parity rule, and the CSP in `SecurityMiddleware` drops the two external script origins.

- **A Bold Reports license file in the install.** `BoldLicense.txt` ships beside the executable as it does for the Designer, covering the Step 4 local viewer and designer. Crystal conversion keeps its own `BOLD_LICENSE_KEY` / vault path when that add-on is installed.

- **Installer size.** The base MSI carries the self-contained .NET 10 runtime, the 36 MB of linked Syncfusion assemblies the Word converter references, the PowerPoint converter's Syncfusion `28.2.3` packages, the Bold Reports data extensions and Playwright Chromium. This is the cost of a product that works on first launch without a download, and it is the reason Crystal is a separate pack rather than a larger base.

- **New error codes.** `DSK-001` (WebView2 runtime absent), `DSK-002` (another instance already running), `DSK-003` (server failed to start), `EXT-001` (a configured data extension is not deployed), `EXT-002` (an extension's license has not been accepted). Prefixes `DSK` and `EXT` are unused; no existing `ErrorCatalogue` or `EventCodes` value is repurposed.

- **A build-pipeline dependency.** The MSI is produced by `@boldreports/build-tasks` and the license prompts by the same installer authoring the Report Designer uses. Bold Reports Migrate becomes a second consumer of that pipeline, including the strong-name key and the code-signing certificate.

- **What does not change.** The 3-step studio, drawers, Tool Studio, compare screens, AI panels, the orchestrator, the state machine, the fidelity ledger, every adapter, and all five test suites. The SPA changes are the capability gate, the native-dialog bridge and the vendored assets — nothing else.
