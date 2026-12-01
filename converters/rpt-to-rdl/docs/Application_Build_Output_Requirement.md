# Application Build Output Restructuring Requirement

## Objective

Modify the application build output structure so that only the main executable and configuration files remain in the `Debug` or `Release` folder, while all other dependent assemblies (DLLs and supporting files) are placed inside a dedicated `Dependencies` subfolder.

---

## Current Behavior

When the application is built in either **Debug** or **Release** mode, all executable files, DLLs, packages, and supporting files are copied directly into the build output folder.

Example:

```text
bin/
 ├── Debug/
 │    ├── CrystalReportToSSRSConverter.exe
 │    ├── CrystalReportToSSRSConverter.exe.config
 │    ├── CrystalReportToSSRSConverter.x86.exe
 │    ├── CrystalReportToSSRSConverter.x86.exe.config
 │    ├── .env
 │    ├── Dependency1.dll
 │    ├── Dependency2.dll
 │    ├── Dependency3.dll
 │    └── ...
```

---

## Required Behavior

After the build process completes:

### Files that must remain in the Debug/Release folder

```text
.env                  (the keys file; written from the template console/.env.example when there is none)
CrystalReportToSSRSConverter.exe
CrystalReportToSSRSConverter.exe.config
CrystalReportToSSRSConverter.x86.exe
CrystalReportToSSRSConverter.x86.exe.config
```

### Create an Dependencies folder

A subfolder named `Dependencies` must be created inside the build output directory.

```text
bin/
 ├── Debug/
 │    ├── .env
 │    ├── CrystalReportToSSRSConverter.exe
 │    ├── CrystalReportToSSRSConverter.exe.config
 │    ├── CrystalReportToSSRSConverter.x86.exe
 │    ├── CrystalReportToSSRSConverter.x86.exe.config
 │    └── Dependencies/
```

### Move all dependent assemblies

All DLL files and other runtime dependency files, except the files listed above, must be moved into the `Dependencies` folder.

Example:

```text
bin/
 ├── Debug/
 │    ├── .env
 │    ├── CrystalReportToSSRSConverter.exe
 │    ├── CrystalReportToSSRSConverter.exe.config
 │    ├── CrystalReportToSSRSConverter.x86.exe
 │    ├── CrystalReportToSSRSConverter.x86.exe.config
 │    └── Dependencies/
 │         ├── Dependency1.dll
 │         ├── Dependency2.dll
 │         ├── Dependency3.dll
 │         ├── PackageA.dll
 │         ├── PackageB.dll
 │         └── ...
```

### Tools and settings (also under `Dependencies`)

The console starts helper programs for each report (Crystal preview, Bold render, Bold designer host, and with an
Anthropic API key the AI assistant) and reads its proving-flow settings from a file. They live under `Dependencies`, never in the root. The tools bound to the Crystal
runtime's bitness (and to the bitness-specific ODBC/OLE DB drivers) are built twice; the x86 executable starts the x86
tools and the x64 executable the x64 ones.

```text
bin/
 ├── Release/
 │    ├── .env
 │    ├── CrystalReportToSSRSConverter.exe
 │    ├── CrystalReportToSSRSConverter.exe.config
 │    ├── CrystalReportToSSRSConverter.x86.exe
 │    ├── CrystalReportToSSRSConverter.x86.exe.config
 │    └── Dependencies/
 │         ├── *.dll, *.pdb, CrystalReportToSSRSConverterEngine.xml
 │         ├── studio.settings.ini
 │         └── tools/
 │              ├── x64/
 │              │    ├── CrystalPreview/   (CrystalPreview.exe, net48 x64)
 │              │    └── BoldRender/       (BoldRender.exe, net48 x64, its own DLLs)
 │              ├── x86/
 │              │    ├── CrystalPreview/   (CrystalPreview.exe, net48 x86)
 │              │    └── BoldRender/       (BoldRender.exe, net48 x86, its own DLLs)
 │              ├── BoldDesignerHost/      (BoldDesignerHost.exe, .NET 8, used by both)
 │              └── AiAssistant/           (RptToRdlAi.exe, .NET 8, used by both; runs only with an Anthropic API key)
```

`build-source.bat <Configuration>` builds the console (x86, then x64) and then the tools; each tool project writes to
its folder above (its `OutputPath`), and the script's final check requires every tool executable above. The `Logs`
folder is created next to the executables on the first run, by the telemetry exporter, not by the build.

The keys live in `.env` beside the executables, written as JSON: `{ "licenseKey": "<your key>", "isOfflineKey": false }`
(`licenseKey` required; optional `anthropicApiKey`, the AI assistant's key, and `databaseLogons`). The output folder holds this one keys file. A build
writes it from a developer's own `console/.env` (git-ignored) when there is one; otherwise from the template
`console/.env.example` (no keys), and then only when the folder has no `.env` yet, so the user's keys are never replaced
by a build. `build-source.bat` cleans the folder first, so a `.env` kept in a build folder is removed by that script;
the durable places for the keys are then `console/.env`, the environment variables and, for the AI key, the key saved
encrypted for the Windows user (`--set-ai-key`, or the console's prompt). The old `BoldLicense.txt` (JSON) is still
read, with a notice, when `.env` has no license key.

---

## Runtime Requirement

After the files are moved:

1. The application must continue to run successfully.
2. The executable must be able to locate and load all dependent assemblies from the `Dependencies` folder.
3. Any assembly resolution mechanism required should automatically redirect dependency loading to the `Dependencies` folder.
4. The solution must work for both Debug and Release builds.
5. Existing functionality must remain unaffected.

---

## Expected Implementation

The implementation should:

- Execute automatically as part of the build or post-build process.
- Create the `Dependencies` folder if it does not already exist.
- Move all dependency DLLs and supporting runtime files into the `Dependencies` folder.
- Exclude the following files from being moved:
  - .env (the keys file)
  - CrystalReportToSSRSConverter.exe
  - CrystalReportToSSRSConverter.exe.config
  - CrystalReportToSSRSConverter.x86.exe
  - CrystalReportToSSRSConverter.x86.exe.config
- Configure assembly probing/loading so that the executables can resolve dependencies from the `Dependencies` folder.
- Support both x64 and x86 executable variants.

---

## Acceptance Criteria

### Build Output Validation

- Only the required EXE, CONFIG, and license files remain in the root Debug/Release folder.
- All DLL files are stored in the `Dependencies` folder.
- No dependency DLLs remain in the root output folder.

### Runtime Validation

- Application launches successfully.
- No assembly loading exceptions occur.
- All features operate correctly.
- Build output structure remains consistent across Debug and Release configurations.

---

## Final Deliverable

Provide the changes required in the project/build configuration so that:

1. Build output is automatically reorganized.
2. Dependencies are stored under an `Dependencies` subfolder.
3. Executables resolve dependencies from the `Dependencies` folder at runtime.
4. The solution works without requiring manual file movement.
