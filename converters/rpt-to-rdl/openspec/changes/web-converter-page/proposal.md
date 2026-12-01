## Why

The converter only runs as a Windows console program. A user has to open a terminal, type paths and read a text table
to see the result. The user asked for a web page instead: choose several `.rpt` files or a whole folder, press
Convert, watch the progress and download the RDL files.

## What Changes

- Add `web/`, a small ASP.NET Core page (net8.0) that runs on the user's own machine and listens on localhost only.
- The page accepts several `.rpt` files, or a folder chosen with the browser's folder picker (subfolders kept).
- For each request it saves the files to a job folder outside the web root and starts the existing console:
  `CrystalReportToSSRSConverter.exe "<input>" --out "<output>"`. The console does all the conversion work, so the page
  produces the same RDL, `needs-review\` folder and `summary.html` as a console run.
- The page shows the console's output while it runs, then the verdict summary and download links: one zip with
  everything, and `summary.html`.
- One conversion runs at a time. The page is for one person on one machine, so it has no sign-in.

## Capabilities

### New Capabilities
- `web-converter-page`: convert uploaded `.rpt` files to RDL from a local web page by running the console converter.

### Modified Capabilities
None. The engine, the console and the tools are unchanged.

## Impact

- New project `web/RptToRdl.Web.csproj` and test project `tests/RptToRdl.Web.Tests/`.
- The page needs a built console (`build-source.bat Release`). It finds the executable through the
  `Converter:ExecutablePath` setting, which defaults to `..\console\bin\Release\CrystalReportToSSRSConverter.exe`.
- The license key stays in the console's `.env`. The page never reads, shows or forwards a key.
- `build-source.bat` is not changed. The page is built and run with `dotnet run --project web`.
