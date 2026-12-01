# AGENTS.md — rpt-to-rdl (Crystal Reports → SSRS/RDL)

## Project purpose
Converts SAP Crystal Reports (`.rpt`) files into SSRS Report Definition Language (`.rdl`) files, and proves each
conversion (snapshots, expression checks, RDL confirmation, design and preview comparison) before delivering it.

## Repo layout
| Path | What it is |
|---|---|
| `src/` | Conversion **engine** (class library) — `CrystalReportToSSRSConverterEngine.csproj`, net48, SDK-style, AnyCPU |
| `console/` | Windows console app: the per-report proving flow around the engine — non-SDK csproj, builds x86 + x64 executables into `console/bin/<Config>/` |
| `tools/` | Processes the console starts per report: `CrystalPreview` (Crystal preview export), `BoldRender` (Bold render, expression check, PDF raster), `BoldDesignerHost` (net8 local host for Bold's designer and viewer), `AiAssistant` (`RptToRdlAi.exe`, net8, one Claude request per call) |
| `tests/` | xUnit (net48): `CrystalReportToSSRSConverterEngine.Tests` (engine, fixtures, golden RDL, the 230 formula pairs in `TestData/formula_pairs.json`) and `CrystalReportToSSRSConverter.Tests` (console rules, tool layout) |
| `web/` | Local web page (`RptToRdl.Web.csproj`, net8.0, `RollForward=LatestMajor`): uploads `.rpt` files or a folder, runs the console as a child process (`"<input>" --out "<output>"`), shows its output and serves a zip and `summary.html`. Localhost only (`http://localhost:5180`), one conversion at a time, jobs in `%LOCALAPPDATA%\RptToRdlWeb\jobs\`. Tests: `tests/RptToRdl.Web.Tests` (net8.0) |
| `docs/` | `RPT-to-RDL-Converter.md` (the converter as built: flow, verdict, engine, mapping, AI, tests) and `Application_Build_Output_Requirement.md` (build output contract) |
| `openspec/` | Spec-driven change proposals |
| `.github/prompts/`, `.github/skills/` | OpenSpec workflow prompts/skills (`opsx-*.prompt.md`) |
| `assemblies/` | Checked-in Crystal Decisions + Bold + Newtonsoft DLLs, only those a csproj references via `HintPath` (version-locked) |

## Tech stack
- **Engine (`src/`)**: .NET Framework 4.8, SDK-style csproj, `LangVersion=latest`, class library. No compile-time Crystal
  reference: the installed runtime is found in the GAC and loaded by reflection (`Extraction/CrystalRuntime.cs`), so one
  engine serves the x86 and the x64 console.
- **Console (`console/`)**: .NET Framework 4.8, *old-style* csproj (ToolsVersion 15.0 — not SDK), `App.config` / `App.x86.config`
- **Tools (`tools/`)**: SDK-style. `CrystalPreview` and `BoldRender` net48, built per bitness; `BoldDesignerHost` net8.0 (Microsoft.NET.Sdk.Web); `AiAssistant` net8.0 (NuGet `Anthropic` 13.3.0).
- **Tests (`tests/`)**: xUnit, net48 (same TFM as the engine)
- Crystal Reports runtime via `CrystalDecisions.*` (13.0.4000.0 tested, 64-bit on this machine)
- Bold Reports (`BoldReports.WPF` 5.3460.16.0 from `assemblies/`), `Bold.Licensing`, `Newtonsoft.Json`; the designer host uses `BoldReports.Net.Core` 15.1.12 (NuGet)
- OpenTelemetry 1.9.0 with a **local file exporter** (`src/OpenTelemetry/LocalOTelFileExporter.cs`) — not a network sink

## Engine module map (`src/`)
The engine extracts every property of a `.rpt` with the Crystal runtime, maps every property to RDL with a ledger,
checks the RDL and writes it (`Pipeline.cs`).

| Module | Contents |
|---|---|
| `Extraction/` | `ReportExtractor` (RAS + engine object dump → `<name>.report.xml`), `CrystalRuntime` (GAC load, bitness-aware), `RecoveryHost` + `CrossTabRecovery`/`ChartTemplateRecovery`/`GroupNameRecovery` (print-engine child processes) |
| `Formula/` | Crystal formula tokenizer/parser → `VbExpressionEmitter` (RDL expressions), `BasicSyntaxTranslator`, `SsrsExpressionCompiler`, `RdlNames` (**highest-risk area**) |
| `Mapping/` | `ReportMapper`, `LayoutMapper`, `ItemMapper`, `ChartMapper`, `DataMapper`, `DatabaseTarget`, `ParameterMapper`, `FormatMapper`, `Styles`, `ImageCatalog` |
| `Model/` | `CNode` (extraction tree), `Ledger` + `MapStatus` (Mapped/Approximated/NotApplicable/NoEquivalent/Unmapped) |
| `Rdl/` | RDL writing helpers: `DesignerShape`, `BoldExpressions`, `SubreportFrames` |
| `Validation/` | `RdlChecks` (namespace, expression compile + repair, Bold Reports load check) |
| `OpenTelemetry/` | Local file exporter + `OTelLoggerSetup` / `OTelLogHelper` |

## Console (`console/`) — the per-report proving flow
`Program.Main` order: `RecoveryHost.TryRun(args)` (a recovery child the engine started: it only recovers, then exits) →
`RecoveryHost.ExecutablePath = <this exe>` → `EnsureBitnessMatchesCrystalRuntime()` → `InitializeLicense()` →
`OTelLoggerSetup.Initialize()` → `Run(args)`. Never reorder bitness → license → OTel: a bitness mismatch must be detected
before touching the license or engine. Setting `ExecutablePath` without the `TryRun` dispatch makes the recoveries recurse.

`modules/ReportJob.cs` runs each report through eight phases (adopted from RptToRdl Studio; the rules are in
`docs/RPT-to-RDL-Converter.md`):

| # | Phase | Where |
|---|---|---|
| 1 | Crystal design snapshot | engine in-process (`ConvertWithResults`: extraction **and** mapping), then `Design/CrystalDesignReader` + `DesignRenderer` |
| 2 | Crystal preview snapshot (static / live / saved / CSV data) | `tools/CrystalPreview`, `Data/PreviewData` (LocalDB `RptToRdlPreview`), PDF raster in `BoldRender --raster` |
| 3 | Extraction summary | the engine's captured console line |
| 4 | Map to RDL | the engine's `RdlResult`s (`MappingRow.From`) |
| 5 | Expression validation (bisect, move into report code, re-render) | `Expressions/ExpressionValidator` + `tools/BoldRender` |
| 6 | RDL confirmation (2016/01 namespace, Bold load, Style/Border) | `ReportJob.RdlStep` |
| 7 | Bold designer + preview snapshots, RDL design drawing | `Snapshots/HostedDesigner` (`tools/BoldDesignerHost` + headless Edge/Chrome), desktop or online designer, `tools/BoldRender` |
| 8 | Compare; verdict CONVERTED / ACCEPTED / NEEDS REVIEW / FAILED | `Compare/DesignComparer`, `ImageComparer`, `JobResult.Decide` |
| AI | With an Anthropic API key and a report below 100%: AI attempts (phases 4-8 again with the assistant's fixes), best attempt kept | `ReportJob.AiAttempts`, `Ai/AiSession`, `tools/AiAssistant` (see "AI assistant" below) |

Output per batch: `<out>\delivered\`, `<out>\needs-review\`, `<out>\summary.html|csv`, `<out>\reports\<report>\`
(`0-source`, `1-crystal-design.png`, `2-crystal-preview.*`, `3-extraction`, `4-rdl`, `5-expressions.csv`, `7-*`, `8-*`,
`report.html`; with the AI: `ai-crystal.xml`, `4-rdl-as-written`, `ai-N\`), and with the AI `<out>\ai-assessment.*.json`.
Settings: `Dependencies\studio.settings.ini` (`Settings.cs`).

Licensing: `modules/LicenseValidator.cs` reads the keys file `.env` next to the exes (else `Dependencies\.env`;
JSON, `{ "licenseKey": "<your key>", "isOfflineKey": false }`, optional `"anthropicApiKey"` and `"databaseLogons"` (an
array); a `.env` of `NAME=value` lines, the earlier format, is still read: `modules/EnvFile.cs`), else the `BOLD_LICENSE_KEY` environment variable, else the old JSON `BoldLicense.txt` (read for one more release,
with a notice). It registers and validates the key and passes it to the tools through the environment
(`BOLD_LICENSE_KEY`, `BOLD_LICENSE_OFFLINE`; optional logons → `RPTTORDL_DB_LOGONS`). `CrystalPreview` and `BoldRender`
exit 3 without it. The repo tracks only the template `console/.env.example` (no keys); `.env` and `BoldLicense.txt` are
git-ignored. A build writes one keys file, `.env`: a developer's `console/.env`, else the template where there is no `.env` yet.
The same file may hold `anthropicApiKey` (the AI assistant's key; it is NOT put in the environment).

## AI assistant (optional)
Adopted from RptToRdl Studio (T-067). With an Anthropic API key, each report that is not 100% goes to the assistant
(`tools/AiAssistant`, `RptToRdlAi.exe fix|assess <request.json> <response.json>`): it gets the whole report and
everything still wrong (untranslated formulas and conditions, properties without an RDL equivalent, expressions Bold
rejects, design differences, errors of the RDL checks, designer, viewer and preview) and answers with expressions, VB
code, item properties and RDL text edits. Phases 4-8 then run again in `reports\<report>\ai-N\`: the engine maps the
phase-1 extraction again with `ai-overrides.json` (`ConvertXmlWithResults`, in-process, no re-extraction), and every fix
is checked like the converter's own. It repeats until 100%, nothing new is proposed, `aiStall` attempts bring no gain or
`aiAttempts` is reached; the best measured attempt is kept (fewest checks failed outright, then the highest rate), so a
fix that makes things worse is never delivered. After the batch the assistant writes an assessment (console and
`summary.html`; the numbers stay the converter's). Settings `ai*` in `studio.settings.ini` (model `claude-opus-5-5`,
`aiAttempts` 0 = no limit, `aiStall` 3, `aiEffort` high, `aiWebSearch`, `aiImages`, `aiDocumentChars`, `aiMaxTokens`,
`aiSeconds`, `aiAssistant`). The tool sends `fallbacks: "default"` (beta `server-side-fallback-2026-07-01`): a request
the model's safety classifiers decline is answered by Anthropic's recommended fallback model in the same call.

**What is sent to Anthropic**: the report definitions (the Crystal report as extracted - sections, objects, formulas,
parameters, groups, table, field and connection names; passwords are never extracted), the RDL files, the snapshot
images (the Crystal and Bold designs and first preview pages - **the first page shows data rows**; `aiImages = false`
sends no images) and the measured results. Never a key. The console prints this in one line when the AI is on.

**The key** (`modules/KeyStore.cs`), first found wins: `"anthropicApiKey"` in the `.env` the console reads (next to
the exes; or `"anthropicApiKey"` of the old `BoldLicense.txt`), else the `ANTHROPIC_API_KEY` environment variable, else
the key saved for the Windows user (DPAPI CurrentUser, `%APPDATA%\CrystalReportToSSRSConverter\keys.dat`). A run
without a path, with the assistant built and no key, asks for it once (hidden) and offers to save it; a skip is
remembered in the same store. `--set-ai-key` / `--clear-ai-key` save or remove the saved key (and the skip), `--keys` shows where
each key comes from (never a value), `--no-ai` converts without the assistant. The key is passed only to the
RptToRdlAi process environment; it is never printed, logged (OTel included) or written to a request, response,
report.html, summary or any other file (`AiAssistantTests`, `KeyStoreTests`).
- Only `console/.env.example` is tracked, and it holds no keys (`KeyStoreTests.TheTrackedKeysTemplateHoldsNoKeys`).
  Keys go in `console/.env` (git-ignored; a build copies it next to the exes), the built output's `.env`, the
  environment, or the saved key. Never commit a `.env` or a `BoldLicense.txt`.
- The console's screens (`modules/ConsoleUi.cs`): one 2-space margin; sections Configuration, Reports to convert,
  Conversion result, Conversion summary, Output & logs (sentence case, a blank line under each heading). Conversion result is one results table filled in while the reports run
  (`BeginTable`/`EndTable`): the running report's row (spinner, bar, percent), the table's bottom border, a blank line,
  the five stages of `ConsoleUi.Stages` and what runs now; when the report is done its row becomes the result and the
  reasons are listed under the table. One live line where the cursor cannot be moved; with `--verbose`, phase lines and
  the table at the end. Write non-ASCII characters as `\u` escapes.

## Tools (`tools/`)
| Tool | Built | Output |
|---|---|---|
| `CrystalPreview` | net48, `-p:Platform=x86` and `x64`; Crystal refs from `assemblies/` (`Private=false`) | `Dependencies\tools\<x86|x64>\CrystalPreview\` |
| `BoldRender` | net48 WPF, `x86` and `x64` (ODBC/OLE DB drivers and DSNs are bitness-specific); Bold refs from `assemblies/`, Syncfusion WPF 20.2.0.36 + `Microsoft.Windows.SDK.Contracts` (NuGet) | `Dependencies\tools\<x86|x64>\BoldRender\` |
| `BoldDesignerHost` | net8.0, once; `BoldReports.Net.Core` + data/CRI 15.1.12 (NuGet) | `Dependencies\tools\BoldDesignerHost\` |
| `AiAssistant` | net8.0, once; `Anthropic` 13.3.0 (NuGet); exe `RptToRdlAi.exe`; key only from `ANTHROPIC_API_KEY` in its environment | `Dependencies\tools\AiAssistant\` |

The x86 console starts the x86 tools, the x64 console the x64 ones (`Settings.Parse`); the net8 tools serve both. Not
adopted from the Studio: `BoldDataExtensions` (PostgreSQL/MySQL/Oracle for BoldRender: CA2100 is an error repo-wide;
needs a decision), `SampleReports`, and the Studio's utility switches (`--check-rdl`, `--relink`, `--view`, `--compare`,
`--raster`).

## Commands
| Action | Command |
|---|---|
| Full build (Windows) | `build-source.bat Release` (or `Debug`) — restores `src`, cleans `console/bin/<Config>/`, builds the console for `x86` **then** `x64`, then the tools |
| Build engine only | `dotnet build src/CrystalReportToSSRSConverterEngine.csproj` |
| Build console x86 / x64 | `dotnet build console/CrystalReportToSSRSConverter.sln -c Release -p:Platform=x86` (or `x64`) |
| Build one tool | `dotnet build tools/CrystalPreview/CrystalPreview.csproj -c Release -p:Platform=x64` |
| Run unit tests | `dotnet test tests/CrystalReportToSSRSConverterEngine.Tests/CrystalReportToSSRSConverterEngine.Tests.csproj` and `dotnet test tests/CrystalReportToSSRSConverter.Tests/CrystalReportToSSRSConverter.Tests.csproj` |
| Run formula pairs | `dotnet test tests/CrystalReportToSSRSConverterEngine.Tests/CrystalReportToSSRSConverterEngine.Tests.csproj --filter FullyQualifiedName~FormulaPairTests --logger "console;verbosity=detailed"` — translates the 230 pairs in `TestData/formula_pairs.json`, prints each result, fails if exact matches drop below 138 or compiling translations below 230 |
| Convert a folder | `console\bin\Release\CrystalReportToSSRSConverter.exe "<folder>" --out "<output folder>"` (no path: interactive prompts) |
| Run the web page | `dotnet run --project web` (needs the console built), then open http://localhost:5180 |
| Web page tests | `dotnet test tests/RptToRdl.Web.Tests/RptToRdl.Web.Tests.csproj` |

### Build output contract (do not break)
After building, `console/bin/<Config>/` must contain **exactly**:
```
.env                                        (the keys file: console/.env, or the template when there is no .env yet)
CrystalReportToSSRSConverter.exe            (x64)
CrystalReportToSSRSConverter.exe.config
CrystalReportToSSRSConverter.x86.exe        (x86)
CrystalReportToSSRSConverter.x86.exe.config
Dependencies\                               (every other file: DLLs, PDBs, studio.settings.ini, tools\)
```
See `docs/Application_Build_Output_Requirement.md`. `build-source.bat` cleans the folder before building — preserve that.
`Logs\` appears next to the exes on the first run (the telemetry exporter creates it), not at build time.

### Runtime constraints
- Conversion **requires Windows** — the Crystal Reports runtime is native and bitness-specific. The app checks bitness at startup (`console/modules/BitVersionChecker.cs`) and exits with code 1 on mismatch. Never remove that check.
- `.env` must always remain in the output root folder next to the EXEs (one keys file; no `.env.example` there).
- The two bitness builds write to the *same* folder deliberately (Telerik ReportDesigner pattern). Shared managed DLLs appear once.
- Phase 7's host mode needs the .NET 8+ runtime and Edge or Chrome; Bold's scripts come from `cdn.boldreports.com`. CSV previews need SQL Server Express LocalDB.

## Key entry points
- `CrystalReportToSSRSConverterEngine.ConvertWithResults(rptFilePath, rdlOutputPath)` → `IReadOnlyList<RdlResult>` (main report first); `Convert(...)` wraps it
- `ConvertXmlWithResults(extractionXmlPath, rdlOutputPath, aiOverridesPath)` maps an existing extraction XML again with the AI assistant's fixes (no `.rpt`); `WriteAiContext = true` makes both write `<name>.ai-context.json`
- `console/modules/ReportJob.cs` — the eight phases; `console/modules/RDLConverter.cs` — input handling and the batch
- Root namespace: `BoldReports.Convertor.CrystalReportToSSRS`

## Code conventions
- XML doc comments (`///`) on public members
- `partial class Program` — main entry in `Program.cs`, helpers split across `modules/` files
- Serialize RDL with namespace `http://schemas.microsoft.com/sqlserver/reporting/2016/01/reportdefinition`
- Namespaces referenced via aliased `using` when they clash
- Root namespace is `BoldReports.Convertor.CrystalReportToSSRS` (**Convertor** — the established spelling; never "fix" it)

## OpenSpec workflow (spec-driven changes)
Non-trivial features go through OpenSpec, not direct implementation:
1. `openspec/changes/<change-name>/` — proposal.md, tasks.md, design.md, specs/
2. Use the `.github/prompts/opsx-*.prompt.md` prompts (explore → propose → apply → archive)
3. Active changes live in `openspec/changes/`; archived/archived-ready specs in `openspec/specs/`
4. When implementing an OpenSpec change, follow its `tasks.md` checklist and update it as tasks complete

## Domain references (read before touching conversion logic)
- `docs/RPT-to-RDL-Converter.md` — the per-report flow and verdict rule, the engine modules and public API, what is
  mapped (sections, groups, items, charts, cross tabs, formats, data, formulas, parameters), the checks before writing,
  the approximations that remain, the mapping ledger statuses, the AI assistant and its key handling, and the tests

## Boundaries
- `assemblies/` holds only the compile-time DLLs a csproj references by `HintPath` (version-locked): never modify, add, delete or regenerate one without the owner's OK
- Never commit build output (`console/bin/`, `src/obj/`, `src/bin/`, `tools/**/obj/`)
- Never commit telemetry export output files
- Don't convert `console/CrystalReportToSSRSConverter.csproj` to SDK-style without an approved OpenSpec change — the x86/x64 dual-output pattern depends on old-style Platform PropertyGroups
- Raise the `FormulaPairTests` floors when a change improves them; never lower them. Many expectations in `formula_pairs.json` predate the current emitter: re-baseline a pair case by case, never from current output
- Ask before touching anything under `openspec/specs/` (those represent archived, agreed specs)

## Gotchas
- `dotnet build` on the old-style console csproj requires the solution file (its `SolutionConfigurationPlatforms` maps `Release|x86` correctly)
- The old-style console gets **no** NuGet compile assets under `dotnet build`: a `PackageReference` there restores but references nothing. That is why the console references the engine's package DLLs by HintPath into `src\bin`, and why the PDF rasteriser (`Windows.Data.Pdf`) lives in `BoldRender --raster`.
- `BoldRender --raster` ends with `TerminateProcess`: after `Windows.Data.Pdf` a normal exit never completes.
- Every new `.cs` in the console needs a `<Compile Include>`; the engine csproj (`EnableDefaultCompileItems=false`) too.
- Repo-wide `.editorconfig` makes the Security analyzers (CA2100, …) errors in SDK-style projects, the tools included.
- Test projects locate the converter root by walking up from their output folder (`RepoPath`, found by `src\CrystalReportToSSRSConverterEngine.csproj`)
- Crystal formula conversion is the highest-risk area; after any change there, run the engine tests (`FormulaPairTests` prints the formula pair counts) and include the results in your summary
