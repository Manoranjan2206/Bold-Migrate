# AGENTS.md — ppt-to-rdl (PowerPoint → RDL)

## Project purpose
Converts Microsoft PowerPoint presentations into SSRS Report Definition Language (`.rdl`) files, exposed through a web UI with an upload page and a report viewer.

## Repo layout
| Path | What it is |
|---|---|
| `PPTRDLConverter.sln` | Solution containing the single web project |
| `PPTRDLConverter/` | ASP.NET MVC 5 web app (.NET Framework 4.6.2, old-style csproj) |
| `PPTRDLConverter/PresentationToRdlConverter.cs` | Core conversion logic (namespace `PresentationToRDL`) |
| `PPTRDLConverter/RDLHelper.cs` | RDL generation/serialization helpers |
| `PPTRDLConverter/RectangleF.cs` | Custom rectangle type used in layout math |
| `PPTRDLConverter/Controllers/` | `HomeController` (upload page), `ReportViewerController` (report viewer API) |
| `PPTRDLConverter/Views/`, `Content/`, `Scripts/` | Razor views, Bootstrap 5 / jQuery front end |
| `PPTRDLConverter/Uploads/` | Runtime upload destination — never commit files here |
| `PPTRDLConverter/Assemblies/` | Checked-in local DLLs referenced via `HintPath` |

## Tech stack
- **ASP.NET MVC 5 + Web API 2** on **.NET Framework 4.6.2** (`TargetFrameworkVersion v4.6.2`) — this is a *legacy* project template with `Global.asax`, `Web.config` transformations (`Web.Debug.config`, `Web.Release.config`), and `packages.config` (NOT PackageReference)
- NuGet packages from `packages.config`: Microsoft.AspNet.Mvc/WebApi 5.2.9, Bootstrap 5.2.3, jQuery 3.7, Newtonsoft.Json 13, SkiaSharp 2.88.8 + HarfBuzz, Syncfusion Presentation/Pdf/DocIO/XlsIO (28.2.3), BoldReports.Web 8.1.6
- Bundling via `Microsoft.AspNet.Web.Optimization` (`App_Start/BundleConfig.cs`)
- Routing via `App_Start/RouteConfig.cs`, filters via `App_Start/FilterConfig.cs`

## Commands
This is a .NET Framework project — standard `dotnet build` does not apply cleanly. Use msbuild (available in a Visual Studio Developer prompt) or build from the IDE:
```
msbuild PPTRDLConverter.sln /p:Configuration=Release
```
Package restore uses `nuget restore PPTRDLConverter.sln` (or the `nuget restore packages.config` equivalent in Visual Studio) — target `net462` packages land in a sibling `packages/` folder which the csproj's import stanza expects.

## Key entry points
- `PresentationToRdlConverter` (internal class in `PresentationToRdlConverter.cs`) — reads PPT via Syncfusion Presentation, emits `RdlDOM.ReportDefinition`
- `HomeController.Upload(HttpPostedFileBase file)` — `[HttpPost]` action that receives the uploaded PPT
- `ReportViewerController : ApiController, IReportController, IReportLogger` — report viewer service
- RDL serialized with namespace `http://schemas.microsoft.com/sqlserver/reporting/2016/01/reportdefinition`

## Upload data flow (`HomeController.Upload`)
Per-request sequence: save posted file into `~/Uploads/<filename>` → `ConvertPptxToRdl(filePath)` (wraps `PresentationToRdlConverter` into a `MemoryStream`) → return `File(rdlData, "application/rdl", "ConvertedReport.rdl")` as a download. Errors are caught per-action and returned as `Content("Error: " + ex.Message)`. Keep conversion work inside `PresentationToRdlConverter`/`RDLHelper` — the controller stays a thin adapter.

## Code conventions
- Follow the existing MVC 5 conventions — no ASP.NET Core idioms (no `IActionResult`, no `[Route]` attribute routing mid-fix, no DI container assumptions)
- `System.Xml.Serialization.XmlSerializer` + `XmlSerializerNamespaces` for RDL output
- PascalCase classes/methods; XML (`///`) doc comments where the pattern already exists; no nullable reference types (net462 ceiling)
- Front-end assets vendored via NuGet (Bootstrap/jQuery) — don't hand-edit `*.min.js`/`*.min.css`; add bundles in `BundleConfig.cs`
- Namespace mirrors project: `PPTRDLConverter.Controllers`, conversion core in `PresentationToRDL`

## Boundaries
- Never commit anything into `PPTRDLConverter/Uploads/` — it is a runtime scratch folder
- Never modify or regenerate anything in `PPTRDLConverter/Assemblies/` (HintPath-referenced binaries) or `Properties/` (assembly info)
- Never convert this project to SDK-style / PackageReference without an explicit ask — the legacy template, `packages.config`, and Web.config transforms are deliberate and known-to-work
- Ignore/mirror `PPTRDLConverter.csproj.user` — user-specific IDE settings, not for agentic edits
- Config secrets (connection strings, license keys) live in `Web.config` — never commit additional secrets or hardcoded license keys in code

## Gotchas
- **Old-style csproj lists every file explicitly** — new `.cs` files must be added to `PPTRDLConverter.csproj` with a `<Compile Include="..." />` entry or they won't compile in the build
- `packages/` folder is not checked in (it sits as a sibling to `PPTRDLConverter/`) — if a package import in the csproj fails, run NuGet restore first
- `ReportViewerController` implements Bold Reports' `IReportController`/`IReportLogger` contracts — signature changes there break the viewer at runtime, not at compile time; verify interface compatibility
- The target framework (4.6.2) lacks modern C# features — no `[init]` properties, records, or nullable reference types; keep C# 7.3-compatible syntax
- `MvcBuildViews` is false by default — a broken Razor view may pass build but fail at request time; after editing views, request a rebuild with `/p:MvcBuildViews=true` to validate, or check syntax carefully
