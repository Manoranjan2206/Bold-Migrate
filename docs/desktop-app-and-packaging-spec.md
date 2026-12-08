# Bold Reports Migrate — Windows Desktop App & Packaging Specification

| | |
|---|---|
| Status | Proposed — implementation plan for [ADR-009](decisions/009-windows-desktop-shell-and-optional-extensions.md). No code written. |
| Date | 2026-12-08 |
| Scope | Windows desktop release covering SSRS/PBIRS, Local RDL folders, Word and PowerPoint. Crystal Reports ships afterwards as an add-on. |
| Reference implementation | `report-designer-app` (Bold Reports Designer standalone app) |

---

## 1. Release Shape

| Decision | Value |
|---|---|
| Shell | WPF `net10.0-windows` + WebView2, self-contained `win-x64` |
| Install model | Per-machine MSI, `@boldreports/build-tasks` gulp pipeline |
| Install path | `C:\Program Files\Bold Reports\Bold Reports Migrate` |
| Per-user data | `%LOCALAPPDATA%\BoldReportsMigrate` |
| Platforms, v1 | Windows only. The Linux container continues to ship unchanged for SSRS, Local RDL, Word and PowerPoint. |
| Licensing | `BoldLicense.txt` beside the executable, as the Report Designer ships it |
| Base install contents | Everything except Crystal — including Playwright Chromium and all Bold Reports data extensions, with the six license-gated providers activated by MSI license acceptance |
| Crystal | Separate nested MSI, released later. SAP `CRRuntime 13.0.x` stays a customer prerequisite. |

### 1.1 What the base release can do

SSRS/PBIRS migration (REST v2.0 and SOAP 2010), Local `.rdl` folder import, Word `.docx`/`.rtf` conversion, PowerPoint `.pptx` conversion, the Quick `.rdl` Compatibility Scanner, the Expression Tester, Bold Reports Bulk Delete, the Step 4 local Viewer and Designer, Playwright render validation, BYOK AI visual review and RDL restructure, dependency-ordered upload, cutover gates, delta sync and the compliance/export packs.

### 1.2 What it deliberately cannot do

Crystal `.rpt` intake and 8-phase proving. The code remains in the build and reports `CRY-001 Ready: false`; the SPA hides the entry point (§4.1). The URL Compatibility Shim remains available but is off by default, as today.

---

## 2. Target Install Layout

```
C:\Program Files\Bold Reports\Bold Reports Migrate\
├─ BoldReportsMigrate.exe              WPF + WebView2 shell (self-contained)
├─ BoldMigrate.dll                     server core (Api)
├─ BoldLicense.txt                     Bold Reports license
├─ LicenseDoc.txt                      third-party license notices (About dialog)
├─ ExtensionsInfo.xml                  catalogue of license-gated data sources
├─ dataextensions.txt                  providers to register when deployed
├─ appsettings.json
├─ data\compatibility-rules.json
├─ wwwroot\                            SPA + vendored jQuery/CodeMirror/BoldReports bundles
├─ office-workers\
│  ├─ word\                            BoldMigrate.Workers.Word.exe + Syncfusion 16.x
│  └─ ppt\                             BoldMigrate.Workers.Ppt.exe  + Syncfusion 28.2.3
├─ .playwright\                        Playwright driver
├─ ms-playwright\                      pre-installed Chromium
├─ crystal-worker\                     created by the Crystal add-on MSI; absent in the base install
└─ Add-ons\
   └─ BoldReportsMigrateCrystal.msi    nested add-on installer (when bundled)
```

```
%LOCALAPPDATA%\BoldReportsMigrate\
├─ boldmigrate.db                      SQLite
├─ settings.json                       persisted operator settings
├─ credentials.vault / .key            DpapiLocal vault (optional)
├─ extensions.json                     per-user data-source license acceptances
├─ staging\                            run-scoped staged definitions, screenshots, evidence
├─ logs\                               boldmigrate-yyyyMMdd.log
└─ app_<pid>\                          WebView2 profile + scratch; removed on exit
```

```
%ProgramData%\BoldReportsMigrate\
└─ extensions.json                     machine-wide data-source approvals set by an administrator
```

---

## 3. Server Core Changes (`BoldMigrate.Api`)

### 3.1 `BoldMigrateServer` — extract the host from `Program.cs`

`src/BoldMigrate.Api/Program.cs:1-499` is top-level statements. Extract everything from the configuration binding through `app.Run()` into:

```
src/BoldMigrate.Api/Hosting/BoldMigrateServer.cs
src/BoldMigrate.Api/Hosting/BoldMigrateStartOptions.cs
src/BoldMigrate.Api/Hosting/MigrateAppPaths.cs
src/BoldMigrate.Api/Hosting/SessionTokenMiddleware.cs
```

`BoldMigrateServer.StartAsync(BoldMigrateStartOptions)` returns a started server exposing `BaseUri`, `Token` and `StartPageUri`, modelled on `app/ReportDesigner.Server/DesignerServer.cs`. `Program.cs` becomes a thin console entry point over it.

**Must not break:** `public partial class Program { }` stays at the end of `Program.cs`. `BoldMigrate.Api.Tests` resolves it through `WebApplicationFactory<Program>`; losing it breaks the whole suite.

**Must not break:** the SQLite schema guards at `Program.cs:165-394` (`EnsureCreated`, the `ValidationResults` rebuild, duplicate-catalog cleanup, `EnsureColumnsAsync`, the `CREATE TABLE IF NOT EXISTS` block) move wholesale into the server core and keep running on both entry points. Invariant 7 requires every new table or column to have a startup guard; that stays true for the desktop path.

### 3.2 `MigrateAppPaths` and `ResolveDataDirectory`

`SettingsController.ResolveDataDirectory` currently resolves in this order: explicit `DatabasePath` → `/app/data` → `AppContext.BaseDirectory`. Insert the desktop branch between the container check and the fallback, selected by `BoldMigrateStartOptions.UseDesktopPaths` rather than by sniffing the environment, so the console host is never silently relocated.

Settings that must be repointed at the per-user roots when desktop paths are active: `StagingRootPath` (defaults to `/migrations`), `DatabasePath`, `LogsPath`, and the `InMemoryCredentialStore` data directory.

`MigrateAppPaths` mirrors `app/ReportDesigner.Server/Hosting/AppPaths.cs`, including `RemoveStaleInstances` so instance folders from a crashed run are collected at next start.

### 3.3 Session token

Port `app/ReportDesigner.Server/Hosting/SessionTokenMiddleware.cs`. Place it ahead of the CSRF check inside `SecurityMiddleware`, active only when `BoldMigrateStartOptions.SessionToken` is set:

- `?t=<token>` on any request sets cookie `bm_session` — `HttpOnly`, `SameSite=Strict`, `Path=/`.
- Any request without a matching cookie or query token returns `403` before reaching a controller.
- The existing `bm_csrf` double-submit flow and `X-BoldMigrate-Csrf` are untouched (invariant 6).
- The `ApplicationStarted` bind guard at `Program.cs:439-495` is skipped when a session token is active; it keeps its current behaviour for the console host and container.

**Check:** the CSRF exemptions for `/api/preview/`, `/api/localreportviewer/` and `/api/localreportdesigner/` exist because the Bold Reports widgets POST without custom headers. Those widgets run in the same WebView2 origin and will carry the session cookie, so the exemption stays scoped to CSRF only — the session gate applies to them.

### 3.4 Data extensions

Replace the hard-coded `RegisterExtensions` list at `Program.cs:398-412` with a loader that reads `dataextensions.txt`, keeps only providers whose assembly is deployed, and logs the rest at `EXT-001`. Port `OptionalExtensionCatalog` and `ExtensionAssemblyResolver` from `app/ReportDesigner.Server/Hosting/`; the resolver matters because MSI-copied extensions are not in `deps.json`.

`ExtensionsInfo.xml` is copied from `report-designer-app` and trimmed to the providers Bold Reports Migrate references.

### 3.5 `GET /api/capabilities`

New `CapabilitiesController`. Shape:

```json
{
  "sourceKinds": [
    { "kind": "SsrsRest",       "installed": true,  "ready": true  },
    { "kind": "WordUpload",     "installed": true,  "ready": true  },
    { "kind": "CrystalFolder",  "installed": false, "ready": false,
      "reason": "CRY-001", "addOn": "Crystal Reports Converter" }
  ],
  "dataExtensions": [ { "name": "BoldReports.Data.MySQL", "active": true, "approvedBy": "user" } ],
  "renderValidation": { "available": true },
  "host": { "mode": "desktop", "version": "1.0.0" }
}
```

`installed` comes from `CrystalWorkerLocator.Locate()` / `OfficeWorkerLocator.Locate()`; `ready` additionally runs the cached preflight. `GET /api/sources` is unchanged — it still lists every source kind the build knows about.

### 3.6 Host bridge for native dialogs

Port `HostProtocol`, `HostMessageHandler`, `IHostCommand` / `HostCommand<TPayload>`, `IFileDialogs` and `wwwroot/js/host-bridge.js` + `host-protocol.js` from the Designer. Commands needed for v1:

| Command | Used by |
|---|---|
| `pickFolder` | Step 1 Local RDL folder, Crystal folder (when installed) |
| `pickFiles` | Step 1 Word / PowerPoint / Crystal upload |
| `saveFile` | Step 3 compliance pack, support bundle, `converted-rdl.zip` |
| `revealPath` | "Open logs folder", "Open staging folder" |
| `appInfo` | About dialog |

The Designer keeps `HostProtocol` names in sync between C# and JS with a test; carry that test across.

---

## 4. SPA Changes (`src/BoldMigrate.Api/wwwroot`)

Three changes. Everything else — the 3-step pipeline, drawers, Tool Studio, Compare/Diff/AI screens — is untouched.

### 4.1 Capability gating

`app.js` already builds the hub from `data-studio-launch` attributes (`app.js:365`, `app.js:468`). Fetch `/api/capabilities` at boot and, for each card whose source kind is not installed, either hide it or render it disabled with an "Add-on not installed" badge and a link to the install instructions. Affected: `#choice-crystal` (`index.html:262`), and `#src-mode-crystal` (`index.html:448`) must not be reachable.

Also gate the Crystal-only Compare chips `#cmp-mode-crystal-ai`, `#cmp-mode-crystal-design`, `#cmp-mode-crystal-preview`, `#cmp-mode-evidence` (`index.html:2072-2081`). They are already `display:none` by default and shown by `isCrystalRun()`, so no change is needed as long as a Crystal run cannot be created — but add the capability check as a second gate.

Keep using `isConvertedRun()` for anything shared with Word/PowerPoint and `isCrystalRun()` only for Crystal artifacts (invariant 13).

### 4.2 Native dialogs

Where `hostBridge.platform === 'windows'`, replace the `webkitdirectory` / `<input type=file>` paths in Step 1 with host-bridge dialogs that post real paths. The browser paths stay for the container and `dotnet run`, selected at runtime, not removed.

Affected inputs: `#crystal-file-input`, `#crystal-folder-input` (`index.html:465-466`), the Word and PowerPoint queue inputs, and `#crystal-input-folder` / the Local RDL folder browser.

### 4.3 Vendor the CDN assets

`index.html:23-26` and `index.html:2284-2293`, and `preview-runner.html:9,25-28`, load from `cdnjs.cloudflare.com` and `cdn.boldreports.com`:

- jQuery `3.6.0`
- CodeMirror `5.37.0` (core, `show-hint`, `sql-hint`, `sql` mode, `vb` mode, 2 stylesheets)
- `bold.reports.common.min.js`, `bold.reports.widgets.min.js`, `bold.report-viewer.min.js`, `bold.report-designer.min.js`, plus the viewer and designer stylesheets

Vendor all of them under `wwwroot/lib/`, drop `https://cdnjs.cloudflare.com` and `https://cdn.boldreports.com` from the CSP in `SecurityMiddleware.BuildContentSecurityPolicy`, and keep the destination-origin allowance (the embedded widgets still call the destination server directly).

**Invariant 5 changes shape:** the rule that the CDN script version must match the `BoldReports.*` NuGet version (`15.1.17`) becomes a rule about the vendored files. A test should assert the vendored bundle version equals the `BoldReports.AspNet.Core` package version. The Designer sources these assets with `tools/Get-DesignerAssets.ps1`; the same approach works here.

---

## 5. Desktop Shell (`src/BoldMigrate.Desktop`)

| File | Responsibility |
|---|---|
| `BoldMigrate.Desktop.csproj` | `net10.0-windows`, `UseWPF`, `UseWindowsForms` (SSAS provider pulls WinForms), `win-x64`, `SelfContained` in Release only, `AppendTargetFrameworkToOutputPath=false` |
| `App.xaml.cs` | Single-instance mutex → splash → `BoldMigrateServer.StartAsync` → `MainWindow`; on exit stop Kestrel off the UI thread with a timeout, then `CleanupInstance()` |
| `MainWindow.xaml.cs` | WebView2 environment rooted at `MigrateAppPaths.BrowserDataFolder`, navigate to `StartPageUri`, `WebMessageReceived` → `HostMessageHandler`, `NavigationStarting` guard against off-origin navigation, download handling, close-guard against an active run |
| `FileDialogs.cs` | `IFileDialogs` over `Microsoft.Win32` / WinForms dialogs |
| `AboutDialog` | Version, `LicenseDoc.txt`, WebView2 and Edge versions |
| `app.manifest`, `boldicon.ico`, `Splash_Screen.png` | Mirror the Designer |

Error codes: `DSK-001` WebView2 runtime absent (offer the Evergreen bootstrapper link), `DSK-002` another instance is running (surface the existing window), `DSK-003` server failed to start.

### 5.1 Close-guard

`MainWindow.OnClosing` calls `GET /api/migration/active-run`. If a run is mid-flight, prompt; on confirm, abandon or pause the run through the existing endpoints, wait for the orchestrator to drain, and kill any live child worker before exiting. A browser tab cannot do this today, which is why a closed tab currently leaves a run in progress with no UI.

---

## 6. Crystal Add-On (Later Release)

| Item | Detail |
|---|---|
| Artifact | `BoldReportsMigrateCrystal.msi`, nested under `Add-ons\` like `Client Library\BoldReportsClientLibrary.msi` in the Designer |
| Payload | `BoldMigrate.Workers.Crystal.exe` (x64), `BoldMigrate.Workers.Crystal.x86.exe`, `Dependencies\`, `Dependencies\tools\` (`CrystalPreview`, `BoldRender`, `BoldDesignerHost`), `src/BoldMigrate.Crystal.Assemblies` output |
| Target | `<InstallDir>\crystal-worker\` |
| Server change | None. Desktop mode already pins `CrystalWorkerLocator` to that directory. |
| Prerequisite | SAP `CRRuntime 13.0.x`, x64 or x86, installed by the customer. The MSI detects it and warns; it does not redistribute it. |
| UI | `/api/capabilities` starts reporting `CrystalFolder` / `CrystalUpload` as installed; the hub card and Step 1 pane light up with no SPA release |

Nothing in the base install is rebuilt to enable Crystal. That is the point of doing the gating through runtime discovery.

---

## 7. Build & Packaging

1. **Version and copyright** from a single `AssemblyInfo.cs` consumed by `Directory.Build.props`, as the Designer does.
2. **Single build:** Building or publishing `BoldMigrate.Desktop` (or `BoldMigrate.Api`) automatically builds the isolated `BoldMigrate.Workers.Word` and `BoldMigrate.Workers.Ppt` libraries and stages their assemblies (with no separate `.exe`s) into `office-workers\word` and `office-workers\ppt`. `CopyCrystalWorkerIfBuilt` stages `crystal-worker\` only when the `net48` Crystal worker has been built locally.
3. **Playwright Chromium** pre-installed into the output so the MSI carries it and the first run needs no download. `RenderValidationEngine` keeps its auto-install fallback for the console and container paths.
4. **Strong-name signing** of app assemblies in Release, then Authenticode signing of the MSI.
5. **MSI authoring** by the build team, reusing the Report Designer installer's license-prompt mechanism driven by `ExtensionsInfo.xml`.
6. **Smoke test** modelled on `tools/e2e/Test-WindowsApp.ps1`: launch the installed exe, assert the server starts, the hub renders, the expected data extensions register, the Crystal card is absent, and a Word conversion completes end to end.

---

## 8. Testing

| Area | Test |
|---|---|
| `BoldMigrate.Api.Tests` | Unchanged — `WebApplicationFactory<Program>` must keep resolving. Add: session-token middleware returns 403 without a token and 200 with one; `/api/capabilities` reports Crystal absent when no worker is on disk. |
| `BoldMigrate.Core.Tests` | `MigrateAppPaths` resolution and stale-instance cleanup; `ExtensionsInfo.xml` parsing and approval precedence (user vs policy vs `"*"`). |
| New `BoldMigrate.Desktop.Tests` | Host-protocol name parity between C# and `host-protocol.js` (port the Designer's test); close-guard decision logic. |
| Invariant regression | A test asserting every provider in `dataextensions.txt` either has a package reference or is listed in `ExtensionsInfo.xml`, mirroring the Designer's. |
| Vendored assets | Assert the vendored Bold Reports bundle version equals the `BoldReports.AspNet.Core` package version (invariant 5). |

`dotnet test` must stay green across all five existing suites on every step of this work.

---

## 9. Open Items

| # | Item | Proposed default |
|---|---|---|
| 1 | Repo placement — this repository vs a sibling like `report-designer-app` | This repository, `src/BoldMigrate.Desktop/`. The server core and SPA are here; a split would version two repos in lockstep. |
| 2 | Who authors the MSI, and is `@boldreports/build-tasks` + Jenkins available for a second product? | Build team, reusing the Report Designer installer sources (they are not in `report-designer-app`). |
| 3 | Executable and Start Menu names; any file-type association | `BoldReportsMigrate.exe`, "Bold Reports Migrate". No file association — `.rdl` belongs to the Designer. |
| 4 | Strong-name key — share `Common/keys/sf.snk` or issue a separate one? | Share, unless release engineering objects. |
| 5 | Bundle Playwright Chromium in the MSI (~150 MB) or keep the first-run download? | Bundle. It is the only option that works air-gapped, and "everything except Crystal" implies it. |
| 6 | Does the Docker/web deployment stay documented and supported as-is? | Yes. The desktop build is additive. |
| 7 | Should the shared server core target `net10.0` *and* `net10.0-windows` now, for later macOS/Linux shells? | Worth doing now if Mac/Linux is at all likely — it costs little today and a lot later. Decision deferred. |

---

## 10. Traceability to the Report Designer

| Bold Reports Migrate | Report Designer source |
|---|---|
| `BoldMigrateServer` | `app/ReportDesigner.Server/DesignerServer.cs` |
| `MigrateAppPaths` | `app/ReportDesigner.Server/Hosting/AppPaths.cs` |
| `SessionTokenMiddleware` | `app/ReportDesigner.Server/Hosting/SessionTokenMiddleware.cs` |
| Data-extension loading | `app/ReportDesigner.Server/Hosting/OptionalExtensionCatalog.cs`, `ExtensionAssemblyResolver.cs`, `dataextensions.txt` |
| Host bridge | `app/ReportDesigner.Server/Host/*`, `wwwroot/js/host-bridge.js`, `host-protocol.js` |
| `src/BoldMigrate.Desktop` | `app/ReportDesigner/` (`App.xaml.cs`, `MainWindow.xaml.cs`, `ReportDesigner.csproj`) |
| Crystal add-on MSI | `Client Library/BoldReportsClientLibrary.msi` nesting pattern |
| Installed layout | `C:\Program Files\Bold Reports\Report Designer` |
