## Purpose

> **Updated 2026-11-22:** the keys file is now `.env` (JSON, `{ "licenseKey": "", "isOfflineKey": false }`, written by the `GenerateLicenseFile` target from `console/.env` or the template `console/.env.example`); it replaced the JSON `BoldLicense.txt`, which the console still reads for one release. References in this change were updated to `.env`.

Standardizes the console application's build output layout so that the produced executables, their configuration files, and the BoldReports keys file (`.env`) sit in the `bin\<Configuration>\` root, while all dependent runtime DLLs are relocated to a sibling `Dependencies` subfolder, with runtime assembly probing configured to load them from there.

## ADDED Requirements

### Requirement: Build output root contains only EXE, config, and license artifacts

After the build completes for any supported `Configuration` (`Debug` or `Release`) and any supported `Platform` (`AnyCPU`, `x86`, or `x64`), the `bin\<Configuration>\` root directory MUST contain only the following items, plus the `Dependencies` subfolder and the `OTel-logs` subfolder:

- `.env`
- `CrystalReportToSSRSConverter.exe` (for `AnyCPU` and `x64` builds)
- `CrystalReportToSSRSConverter.exe.config` (for `AnyCPU` and `x64` builds)
- `CrystalReportToSSRSConverter.x86.exe` (for `x86` builds)
- `CrystalReportToSSRSConverter.x86.exe.config` (for `x86` builds)

No other files (DLLs, package payloads, satellite assemblies, etc.) MUST remain in the output root after the build.

#### Scenario: Release AnyCPU build root contents
- **WHEN** a `Release|AnyCPU` build of the console project completes
- **THEN** `bin\Release\` contains `.env`, `CrystalReportToSSRSConverter.exe`, `CrystalReportToSSRSConverter.exe.config`, a `Dependencies` subfolder, and an `OTel-logs` subfolder, and no `.dll` files are present in the root.

#### Scenario: Release x86 build root contents
- **WHEN** a `Release|x86` build of the console project completes
- **THEN** `bin\Release\` contains `.env`, `CrystalReportToSSRSConverter.x86.exe`, `CrystalReportToSSRSConverter.x86.exe.config`, a `Dependencies` subfolder, and an `OTel-logs` subfolder, and no `.dll` files are present in the root.

#### Scenario: Debug build root contents
- **WHEN** a `Debug` build of the console project completes for any supported platform
- **THEN** the output root follows the same shape as the corresponding `Release` build (no DLLs in the root; only the EXE, EXE config, license, `Dependencies`, and `OTel-logs`).

### Requirement: Dependencies subfolder holds all dependent runtime DLLs

After the build completes, every `.dll` file that is part of the console application's runtime closure (including the engine library `CrystalReportToSSRSConverterEngine.dll`, third-party dependencies such as `BoldReports.WPF.dll`, `Bold.Licensing.dll`, `Newtonsoft.Json.dll`, and the OpenTelemetry/Microsoft.Extensions.*/System.* runtime DLLs) MUST be located inside the `bin\<Configuration>\Dependencies\` subfolder. No `.dll` from the runtime closure MUST remain in the output root.

#### Scenario: Engine and third-party DLLs are moved
- **WHEN** a build completes
- **THEN** `bin\<Configuration>\Dependencies\` contains `CrystalReportToSSRSConverterEngine.dll` plus every third-party runtime DLL copied from the referenced assemblies and NuGet packages, and none of those files are present in `bin\<Configuration>\` directly.

#### Scenario: PDBs follow DLLs
- **WHEN** a Debug build produces `.pdb` files alongside DLLs
- **THEN** the corresponding `.pdb` files are also placed in the `Dependencies` subfolder so the EXE in the root can resolve them via standard probing.

### Requirement: Build automation is part of the build pipeline

The reorganization of build output into the `Dependencies` subfolder MUST occur automatically as part of the build process for every supported configuration/platform. No manual file movement, post-build scripts run outside MSBuild, or developer action MUST be required to produce the required layout.

#### Scenario: Clean build produces correct layout
- **WHEN** a developer runs `dotnet msbuild` (or `msbuild`) against the console project after deleting `bin\`
- **THEN** the resulting `bin\<Configuration>\` directory matches the required root contents and the `Dependencies` subfolder is populated without any further intervention.

#### Scenario: Incremental build preserves the layout
- **WHEN** a build is rerun without deleting `bin\`
- **THEN** any DLLs that were already in the output root are moved into the `Dependencies` subfolder and the root continues to contain only the EXE, EXE config, license, and the two subfolders.

### Requirement: Executable resolves dependencies from the Dependencies subfolder at runtime

The console executable MUST be able to load every relocated runtime dependency from the `Dependencies` subfolder without code changes (no `AppDomain.AssemblyResolve` hooks, no custom `Assembly.LoadFrom` calls in application code). This MUST be achieved through standard CLR assembly probing configuration.

#### Scenario: Application starts and loads dependencies
- **WHEN** a user launches `CrystalReportToSSRSConverter.exe` (or `CrystalReportToSSRSConverter.x86.exe`) from `bin\Release\`
- **THEN** the runtime resolves `CrystalReportToSSRSConverterEngine.dll`, `BoldReports.WPF.dll`, `Bold.Licensing.dll`, `Newtonsoft.Json.dll`, the OpenTelemetry assemblies, and the Microsoft.Extensions.* / System.* runtime assemblies from the `Dependencies` subfolder, and the application starts without `FileNotFoundException` or `IOException` assembly-load failures.

#### Scenario: Binding redirects are honored
- **WHEN** the EXE config declares binding redirects (for CrystalDecisions.*, Microsoft.Extensions.Logging*, System.Text.Json, System.Text.Encodings.Web, etc.) and the target assembly now lives in the `Dependencies` subfolder
- **THEN** the runtime still applies the binding redirect while loading the assembly from the `Dependencies` subfolder.

### Requirement: Runtime configuration carries a Dependencies probing path

Both `App.config` (used by `AnyCPU`/`x64`) and `App.x86.config` (used by `x86`) MUST declare a CLR assembly probing path that includes the relative `Dependencies` subfolder so the executable can locate relocated dependencies. The probing path MUST be expressed relative to the EXE directory.

#### Scenario: Probing path present in both App.config files
- **WHEN** the console project is built
- **THEN** the produced `CrystalReportToSSRSConverter.exe.config` and `CrystalReportToSSRSConverter.x86.exe.config` each contain a `<runtime><assemblyBinding><probing ... privatePath="Dependencies" />` element (or an equivalent `probing` element) that adds `Dependencies` to the searched paths.

#### Scenario: Probing path is relative to the EXE
- **WHEN** the EXE is launched from a directory that is not the working directory (for example, via a shortcut or scheduled task)
- **THEN** the CLR still locates the `Dependencies` subfolder using the EXE's base directory because the probing path is resolved relative to the EXE base directory.

### Requirement: Non-assembly runtime artifacts remain in the output root

The reorganization MUST NOT move non-assembly runtime artifacts that the application or the build depends on into the `Dependencies` subfolder. Specifically:

- `.env` MUST remain in the output root.
- The `OTel-logs` directory (created by the existing build target for OpenTelemetry log output) MUST remain in the output root as a sibling of `Dependencies`.
- The EXE and EXE `.config` files MUST remain in the output root.

#### Scenario: License and log directory are not relocated
- **WHEN** a build completes
- **THEN** `.env` is present in the output root (not under `Dependencies\`) and an `OTel-logs` directory exists as a sibling of `Dependencies` (or will be created at runtime by the application).
