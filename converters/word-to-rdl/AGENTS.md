# AGENTS.md — word-to-rdl (Word → RDL)

## Project purpose
Converts Microsoft Word documents (`.doc`/`.docx`) into SSRS Report Definition Language (`.rdl`) files.

## Repo layout
| Path | What it is |
|---|---|
| `console/` | CLI converter — `WordToRDL.csproj` (net8.0, self-contained, win-x64, single-file publish), `WordToRdlConverter.cs`, `RDLHelper.cs`, `Converter.cs`, `Logger.cs` (log4net) |
| `web/` | ASP.NET Core web app (net6.0) — REST API + views wrapping the same conversion |
| `console/Test Sample/` | Sample documents for manual testing |
| `Assemblies/` | Checked-in local DLLs referenced via `HintPath` (Bold.Licensing, BoldReports.WPF, Newtonsoft.Json, SkiaSharp.HarfBuzz, Syncfusion.*) |

## Tech stack
- **console**: .NET 8.0, `PublishSingleFile`, `SelfContained`, `RuntimeIdentifier=win-x64`; log4net 2.0.15; System.Drawing.Common 8.0.1
- **web**: ASP.NET Core 6.0 (`Microsoft.NET.Sdk.Web`), nullable enabled, implicit usings enabled; Newtonsoft.Json 13, SkiaSharp 2.88.8, log4net 2.0.17, Syncfusion DocIO/DocIORenderer portable + HarfBuzz native assets (Linux included)
- Root namespace: `WordToRDL` (console), `WordToRDL.Controllers` (web)

## Commands
| Action | Command |
|---|---|
| Build console | `dotnet build console/WordToRDL.sln` |
| Publish console | `dotnet publish console/WordToRDL.csproj -c Release` (single-file, self-contained win-x64) |
| Build web | `dotnet build web/WordToRDL.sln` |
| Run web | `dotnet run --project web` |
| Run console (converted Excel-free) | `WordToRDL.exe <input-doc> <output-folder>` |
| Run console (with data source) | `WordToRDL.exe <input-doc> <output-folder> <CSV\|ODBC\|OLEDB> <connection-string> <db-file-path>` |

CLI contract details are in `console/README.md` — treat that file as the user-facing source of truth for arguments. Any change to argument parsing must be reflected there.

## Key entry points
- `RDLHelper.ConvertToRDL(string wordFilePath, string dataProvider, string connectionString, string csvFilePath, bool isDBPresent)` in `console/RDLHelper.cs`
- `web/Controllers/ConversionController.cs` — `POST /api/word-to-rdl` (multipart form: `docFile`, optional `csvFile` + `enableDataSource`); max upload 20 MB
- web also has `HomeController` (classic MVC views) alongside the API controller

## Code conventions
- XML doc comments (`///`) on members; constructors and fields are doc-commented
- `#region Constants / Fields / Methods` grouping (see `ConversionController.cs`)
- Private fields are `_camelCase` in web code (`_maxFileSize`, `_jsonFilePath`, `_enableDataSource`); ALL-CAPS for constants; PascalCase everywhere else
- Logging via log4net — `web/LoggerConfig.xml` / `console/Log4Net.config`; use `LoggerManager` wrapper, don't use `Console.WriteLine` in the web project for operational logging
- RDL output serialized with namespace `http://schemas.microsoft.com/sqlserver/reporting/2016/01/reportdefinition`
- File-scoped nullability is enabled in web (`string?`), console is non-nullable — keep it that way per project
- Root namespaces: `WordToRDL` (console + web core), `WordToRDL.Controllers` (web controllers)

## Web upload flow (`ConversionController.WordToRDL`)
Per-request sequence: generate `guid` + timestamped folder under `wwwroot/<guid>_<ddMMyyyy_HHmm>/` → configure log4net to that folder's `errorlog.log` → ensure `wwwroot/appdata/` exists → read multipart form (`docFile`, optional `csvFile`, `enableDataSource` bool) → convert → track status in `wwwroot/appdata/infolog.json` → return RDL (zip on datasource flow). All per-upload state hangs off that `wwwroot/<guid>_*` folder — never write to shared mutable paths elsewhere.

## Boundaries
- Never modify or regenerate anything in `Assemblies/` (from binaries referenced by `HintPath`)
- Never commit upload/run artifacts: `wwwroot/<guid>_<date>/`, `wwwroot/appdata/`, `obj/`, `bin/`, published single-file EXEs
- License keys/registration for Bold/Syncfusion controls must never be hardcoded or committed — check existing license initialization patterns (e.g., `Bold.Licensing` reference) before adding Bold/Syncfusion UI components
- Don't bump the web project from net6.0 or console from net8.0 without an explicit ask — Linux-native package set (SkiaSharp/HarfBuzz `NativeAssets.Linux`) is there for Linux deployment compatibility
- Max upload size (20 MB in `ConversionController`) is a deliberate product decision — treat as a requirement, update constants near it, don't silently change it

## Gotchas
- The console app publishes **self-contained single-file for win-x64** — not cross-platform; `System.Drawing.Common` only works on Windows at runtime
- The web app supports CSV data-source binding during conversion, same as the console CLI (`enableDataSource` + `csvFile` form fields)
- `console/` and `web/` are **separate solutions** — a change in shared code (e.g., conversion logic in `RDLHelper.cs`) often needs to be mirrored in both projects since each has its own copy of `RDLHelper.cs` / converter classes; check both before finishing a task
- `web/Program.cs` reads `appsettings.json` + `appsettings.Development.json` — connection/profile settings may live there, don't assume defaults
