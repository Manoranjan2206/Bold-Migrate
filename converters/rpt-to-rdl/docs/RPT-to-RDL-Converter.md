# RPT to RDL converter

Converts SAP Crystal Reports `.rpt` files to RDL 2016/01
(`http://schemas.microsoft.com/sqlserver/reporting/2016/01/reportdefinition`, SSRS and Bold Reports). The **engine**
extracts every property of a report with the installed Crystal runtime, maps every property to RDL with a ledger, then
checks the RDL and writes it. The **console** runs each report through eight phases that prove the conversion
(snapshots, expression checks, RDL confirmation, design and preview comparison). It delivers the report or keeps it
for review.

```
.rpt --extraction--> <name>.report.xml --mapping--> <name>.rdl (+ one .rdl per subreport)
      (Crystal        every property     (ledger)     checked: expressions compile, report code compiles,
       runtime)       and value                       names unique, Bold Reports reads it back
```

## Build

Requires Windows, the .NET SDK, .NET Framework 4.8 and the SAP Crystal Reports runtime (13.0.x) in the bitness you run.

```
build-source.bat Release        (or Debug; with no argument it pauses at the end)
```

`build-source.bat` restores the engine (`src/`). It cleans `console\bin\<Config>\` and builds the console twice, `x86`
then `x64`, into that same folder. Then it builds the tools: `CrystalPreview` and `BoldRender` once per bitness,
`BoldDesignerHost` and `AiAssistant` once. The output root holds exactly `.env` (the one keys file), the two executables
(`CrystalReportToSSRSConverter.exe` x64, `CrystalReportToSSRSConverter.x86.exe` x86) and their `.exe.config` files,
plus `Dependencies\` for everything else (tools under `Dependencies\tools\`). The contract is in
[Application_Build_Output_Requirement.md](Application_Build_Output_Requirement.md).

Single projects:

| What | Command |
|---|---|
| Engine | `dotnet build src/CrystalReportToSSRSConverterEngine.csproj` |
| Console | `dotnet build console/CrystalReportToSSRSConverter.sln -c Release -p:Platform=x86` (or `x64`) |
| One tool | `dotnet build tools/CrystalPreview/CrystalPreview.csproj -c Release -p:Platform=x64` |

The engine (net48, SDK-style) has no compile-time Crystal reference. It finds the installed runtime in the GAC and loads
it by reflection (`Extraction/CrystalRuntime.cs`), so the same engine serves the x86 and the x64 console. The console
csproj is old-style (not SDK). The engine csproj sets `EnableDefaultCompileItems=false`. In both, a new `.cs` file needs
an explicit `<Compile Include>`.

## Run

```
console\bin\Release\CrystalReportToSSRSConverter.exe [<report.rpt | folder>] [--out <folder>] [options]
```

Use the `.x86.exe` for a 32-bit Crystal runtime. Startup order: a recovery child process started by the engine only
recovers and exits. Otherwise the bitness check runs first (exit 1 when the process does not match the Crystal
runtime), then the logo and the Bold Reports licence: `licenseKey` in `.env` next to the executables (else
`Dependencies\.env`), else the `BOLD_LICENSE_KEY` environment variable, else the old `BoldLicense.txt` (read with a
notice). `.env` is JSON, `{ "licenseKey": "<your key>", "isOfflineKey": false }`, with the optional `"anthropicApiKey"` and
`"databaseLogons"` (an array); a `.env` of `NAME=value` lines, the earlier format, is still read. Fill in the keys in
that `.env`. Then telemetry (a local file exporter, `Logs\` next to the
executables).

The console prints one 2-space margin and these sections:

- Configuration: the licence line, then the AI assistant's line. Its key is asked for once, and a skipped key is not
  asked for again.
- Reports to convert: two questions on one row each, `Crystal report (single file or folder)` and
  `Save RDL files to (Enter: ConvertedRdl beside it)`.
- Conversion result: one results table (`#` with the mark and `1/2`, Reports (.rpt), Status, Conversion %, Time, and AI with the AI
  assistant), filled in while the reports run. The running report's row shows a spinner, a progress bar and the
  percent; under the table's bottom border come the five stages Crystal report analysis › Mapping to RDL › Check
  generated RDL › Generate report snap › Visual differences, and what runs now. The stages always show their full
  names on one row: the converter widens a narrower console window to fit them (about 121 columns). A terminal that
  does not let a program size its window (Windows Terminal) keeps its width, and the row then continues on a second
  row after a "›". The reason of each report that is not converted is listed under the table.
- Conversion summary: the rate, the counts, the AI assistant, the total time.
- Output & logs: the RDL files, the summary page and the log file.

| Option | Meaning |
|---|---|
| `--out <folder>` | Output folder. Default: `ConvertedRdl` inside the input folder (or next to the input `.rpt`). |
| `--designer auto\|host\|desktop\|online\|none` | Where the phase-7 designer snapshot is taken. `auto` picks host when it is built and a browser is found, else the desktop Report Designer when installed, else online. `online` uploads the RDL to Bold Reports' demo designer. |
| `--no-designer` | Same as `--designer none` (the report then needs review). |
| `--data <folder>` | CSV files (`<table>.csv`) the previews read when the report's database cannot be reached. Can be repeated. |
| `--verbose` | Print every phase of every report. |
| `--progress` | Show the progress line even when the output looks redirected. |
| `--no-ai` | Convert without the AI assistant even when a key is set. |
| `--set-ai-key`, `--clear-ai-key`, `--keys` | Save or remove the Anthropic API key, or show where each key comes from (never a value). |
| `-h`, `--help` | Usage. |

A folder is searched recursively. Its `.rpt` files are converted one by one, and the subfolders are mirrored in the
output. Without a path the console asks for an input (a `.rpt` or a folder) and an optional output folder, then repeats
until you stop.

**Exit code** (with a path): 0 when every report was converted or accepted, 2 otherwise, 1 when a tool is missing (or
the bitness check failed).

Settings are in `Dependencies\studio.settings.ini` (`key = value`; a missing file means every default). Among them:
tool paths, `designerMode`, `timeoutSeconds` (600), `previewMatch` (0.75), `designImageMatch` (0.96), `acceptRate`
(95), `designTarget` (98), `comparePreview` (auto), `dataFolders`, `previewPages` (2) and the `ai*` settings.

### Web page

`web/` is a local web page for the same conversion. It does not convert anything itself: it saves the upload and runs
the console with `"<input>" --out "<output>"`, so the RDL, `needs-review\` and `summary.html` are the same as a console
run. Build the console first (`build-source.bat Release`), then run the page:

```shell
dotnet run --project web
```

Open http://localhost:5180. Choose several `.rpt` files, or a whole folder (subfolders are kept), and press Convert.
The page shows the console's output while it runs, then the output files, a zip of everything and `summary.html`.

- The page listens on localhost only and has no sign-in. It is meant for one person on their own machine.
- One conversion runs at a time. A second one waits for the first.
- Upload names are checked: each must end in `.rpt` and stay inside the job folder (no `..`, rooted paths or drive
  letters). One bad file rejects the whole request before anything is written. Caps: 50 MB per file and 200 MB per
  request (`Upload` in `web/appsettings.json`).
- Jobs are kept in `%LOCALAPPDATA%\RptToRdlWeb\jobs\<id>\` (`Jobs:Root` changes it), outside the web root. They are
  not deleted automatically.
- `Converter:ExecutablePath` names the console (default `..\console\bin\Release\CrystalReportToSSRSConverter.exe`).
  Point it at `CrystalReportToSSRSConverter.x86.exe` when the installed Crystal runtime is 32-bit.
- The license key stays in the console's `.env`. The page never reads it.

## The per-report flow

`console/modules/ReportJob.cs`. Phases 1-3 run once. Phases 4-8 run for the static conversion and again for each AI
attempt.

| # | Phase | Tool |
|---|---|---|
| 1 | Crystal design snapshot | Engine in-process (`ConvertWithResults`: extraction and mapping in one call), then `Design/CrystalDesignReader` + `DesignRenderer` draw the design |
| 2 | Crystal preview snapshot. Data mode: static, live, saved records, or CSV (data folders, else dummy rows, loaded into LocalDB `RptToRdlPreview`) | `tools/CrystalPreview` (net48, per bitness), `Data/PreviewData`, PDF raster by `BoldRender --raster` |
| 3 | Extract properties (summary of the extraction) | The engine's captured console line |
| 4 | Map to RDL | The engine's `RdlResult`s (`MappingRow.From`) |
| 5 | Expression validation. Render with sample data; bisect the expressions behind an error; move the culprit into the report code; render again | `Expressions/ExpressionValidator` + `tools/BoldRender` |
| 6 | RDL confirmation: 2016/01 namespace, Bold Reports load check, every item has `Style/Border` | `ReportJob.RdlStep` |
| 7 | Bold designer and viewer snapshot, Bold preview, RDL design drawing | `Snapshots/HostedDesigner` (`tools/BoldDesignerHost` + headless Edge/Chrome), or the desktop or online designer; `tools/BoldRender` |
| 8 | Compare design (position and size within 1/96 inch, font, colours, borders, alignment, rotation, static text, suppression) and the first preview pages | `Compare/DesignComparer`, `Compare/ImageComparer` |
| AI | Optional: phases 4-8 again with the assistant's fixes (see below) | `Ai/AiSession`, `tools/AiAssistant` |

### Verdict

The conversion rate (`JobResult.SuccessRate`) is the **lowest** of these shares, so no part hides another:

- **mapping**: extracted properties that are Mapped, Approximated or NotApplicable, of all properties;
- **expressions**: expressions that compile and that Bold Reports' engine accepts, of all (0 when the report code does
  not compile);
- **design**: design checks that match Crystal or differ only by an approximation the ledger documents, of all checks.
  When the design drawings are less alike than `designImageMatch` (0.96), the share is at most their likeness;
- **preview**: only when the first pages were compared (the report's own data was available). 1 when they match,
  else their likeness. They match when Bold has every compared page and the lowest page is at least `previewMatch`
  (0.75) alike.

Some failures are not measured by the rate. If the report could not be read, or the RDL check (phase 6), the designer,
the viewer or the preview comparison failed, the report needs review whatever its rate.

| Verdict | Rule |
|---|---|
| `CONVERTED 100%` | RDL written and every check passed. |
| `ACCEPTED <rate>` | Not 100%, nothing failed outright, rate >= `acceptRate` (95%) and design >= `designTarget` (98%). |
| `NEEDS REVIEW` | RDL written, neither of the above. |
| `FAILED` | No RDL written. |

Converted and accepted reports are copied to `delivered\`, the others to `needs-review\`.

## Output folder (per batch)

```
<out>\
  delivered\<subfolders>\<report>\       the RDL files of converted and accepted reports (subreport paths relinked)
  needs-review\<subfolders>\<report>\    the RDL files of the others
  summary.html, summary.csv              one row per report
  ai-assessment.request.json / .response.json   with the AI assistant
  reports\<subfolders>\<report>\
    0-source\<report>.rpt                the copy the tools read (taken with shared access; the original is never touched)
    1-crystal-design.png
    2-crystal-preview.pdf / .json / page PNGs, 2-crystal-saved-data.xml, 2-data\ (CSV data when used)
    3-extraction\                        <report>.report.xml and the rest of the extraction
    4-rdl\                               <report>.rdl, <Subreport>.rdl, <report>.mapping.csv, <report>.mapping-summary.txt
    5-expressions.csv
    7-bold-designer.png, 7-bold-viewer.png/.txt, 7-bold-preview.pdf + page PNGs, 7-rdl-design.png, 7-host\
    8-design-checks.csv, 8-design-crystal-items.png, 8-design-rdl-items.png, 8-design-diff.png, 8-preview-diff-pN.png
    report.html                          the evidence page
    error.log                            only after an unexpected error
    ai-crystal.xml, 4-rdl-as-written\, ai-N\   with the AI assistant (ai-N holds phases 4-8 of attempt N)
```

## Engine

Root namespace `BoldReports.Convertor.CrystalReportToSSRS` ("Convertor" is the established spelling).

| Module | Contents |
|---|---|
| `Extraction/` | `ReportExtractor` (RAS + engine object dump to `<name>.report.xml`), `CrystalRuntime` (GAC load, bitness-aware), `RecoveryHost` + `CrossTabRecovery` / `ChartTemplateRecovery` / `GroupNameRecovery` (print-engine child processes) |
| `Formula/` | Crystal formula tokenizer and parser, `VbExpressionEmitter` (RDL expressions), `BasicSyntaxTranslator`, `CodeFunctionBuilder`, `SsrsExpressionCompiler`, `RdlExpressionValidator` |
| `Mapping/` | `ReportMapper`, `LayoutMapper`, `ItemMapper`, `ChartMapper`, `DataMapper`, `DatabaseTarget`, `ParameterMapper`, `FormatMapper`, `Styles`, `ImageCatalog`, `AiOverrides` |
| `Model/` | `CNode` (the extraction tree), `Ledger` + `MapStatus` |
| `Rdl/` | RDL writing helpers: `DesignerShape`, `BoldExpressions`, `SubreportFrames` |
| `Validation/` | `RdlChecks`: the checks before writing |
| `OpenTelemetry/` | Local file exporter, `OTelLoggerSetup`, `OTelLogHelper` |
| `Pipeline.cs` | `.rpt` to extraction XML to RDL files and mapping report, per file |

Public API (`CrystalReportToSSRSConverterEngine`):

| Member | What it does |
|---|---|
| `IReadOnlyList<RdlResult> ConvertWithResults(string rptFilePath, string rdlOutputPath)` | Extracts and maps one `.rpt`. Next to the RDL it writes one RDL per subreport (`<Subreport>.rdl`, see What is mapped), `<name>.mapping.csv`, `<name>.mapping-summary.txt`, and the extraction under `extraction\`. Returns one result per RDL, main report first. A licence that does not validate ends the process (`Terminate(1)`). |
| `void Convert(string rptFilePath, string rdlOutputPath)` | `ConvertWithResults` without the results. |
| `IReadOnlyList<RdlResult> ConvertXmlWithResults(string extractionXmlPath, string rdlOutputPath, string aiOverridesPath)` | Maps an earlier extraction XML again without the `.rpt`, applying the AI assistant's fixes from `ai-overrides.json` (null for none). Each fix is checked like the converter's own output. A licence that does not validate throws `InvalidOperationException`. |
| `bool WriteAiContext` | When true, both conversions also write `<name>.ai-context.json`: the report's fields, parameters, groups and formulas as Crystal and RDL name them. |

### What is mapped

- **Page**: size (from the content size and margins), margins, orientation.
- **Layout**: page header and footer sections are stacked in the page bands. Report header and footer sections become
  body rectangles. Group header, detail and group footer sections become the rows of one tablix whose row groups are
  the Crystal groups. Also mapped: section and area suppression (static and formula), suppress-if-blank, background
  colour (static and formula), keep together, page breaks before/after (with formula conditions), page number reset,
  repeat group header, keep group together, and drill-down hiding (with toggles from the parent group header).
  A section Crystal never shows (suppressed, or shown only in a drill-down view) is still written, hidden, with its
  objects: a report header/footer section as a hidden row at the top/bottom of the data tablix, a page header/footer
  section as a hidden rectangle that adds no height to its band. Bold Reports keeps the space of a hidden body item
  (and breaks the pages wrongly next to the data tablix); a hidden tablix row takes none. A report without data has no
  tablix: there such a section is left out, and the ledger says so (Approximated, "not written"). A section suppressed
  without a condition is hidden on its own rectangle as well as on its row (as the designer shows it); a section hidden
  only for drill-down is hidden by its row alone (toggled open, it shows its objects), and a conditional suppression
  stays on the row. An object suppressed by its own format is hidden on its own element wherever it is written.
- **Groups**: group expressions; date grouping (daily to annually, by hour, minute or second, AM/PM); specified order
  with named groups and the "others" rule; group sort direction; the group selection formula (as the innermost group's
  filter); groups sorted by a summary: all, Top N, Bottom N, and Top/Bottom N percent (`TopPercent`/`BottomPercent`
  filters, or the "others" group with the percentage of the group count rounded up); new page after N visible groups (a
  page group on `Code.crGroupRank`, counted per outer group when nested).
- **Items**:
  - text: paragraphs and runs, fonts per run, embedded fields with their formats, and "suppress embedded field blank
    lines" (as conditional line breaks);
  - fields: database, formula, parameter, running total, summary, `GroupName` and special fields; field headings;
  - lines and boxes, including those spanning several sections (as joined segments);
  - pictures: embedded images (PNG). A graphic location formula shows the file it names, and the embedded picture when
    it is empty. Blob fields;
  - subreports: each gets its own RDL, with linked parameters. On-demand subreports become drill-through links. The
    RDL is named by the subreport alone: an imported subreport by the base name of its source .rpt when that file
    exists (RAS `SubreportObject.SubreportLocation`), else by its name without a trailing ".rpt". Characters Windows
    does not allow become `_`; a name already taken (by the main report or another subreport, ignoring case) gets
    `_2`, `_3`. A subreport's own page header and footer are its RDL's (RDL, like Crystal, does not print them inside
    the parent);
  - charts: every Crystal chart type and subtype (bar, line, area, pie, doughnut, 3D, XY scatter, radar, bubble, stock,
    Gantt, funnel, numeric axis; gauges become gauge panels). Also categories, series, titles, legend, axes, data
    labels, the chart template's colours, fills, borders, grid lines, label rotation and data labels (see Chart templates),
    tool tips and hyperlinks;
  - cross tabs: a matrix with row and column groups, summaries, grand totals and style.
- **Formats**:
  - number: decimals, thousands separator, negative style, currency symbol and position, rounding, zero handling,
    reverse sign;
  - date, time and date-time: system default or explicit order, separators, day of week, 12/24 hour, AM/PM;
  - also boolean output words, HTML text, RTF text (`MarkupType` HTML through `Code.RtfToHtml`, which keeps paragraphs,
    line breaks, tabs, bold, italic, underline, strikethrough, font size and colour), indents, line spacing, reading order, and hide duplicates.
- **Styles**: font family, size, weight, italic, underline and strike-through, colour, borders per side, background,
  alignment, vertical alignment, rotation, tool tips and hyperlinks. Condition formulas are carried on colour, style,
  size, font, decoration, background, border colour and style, suppression, alignment, hyperlink, tool tip and display
  string.
- **Data**:
  - data source and connection string (ODBC, SQL Server, OLE DB, Oracle, XML), one data source per connection
    (provider, connect string and logon);
  - datasets named as Crystal's Field Explorer names the tables, each by its alias (a valid RDL name, unique in the
    report). The report's dataset, which every data region, group, chart and scoped aggregate reads, is named after the
    first table of Crystal's first table's group of linked tables (the source of the group's first link), or after the
    stored procedure (without its `;1`) or the command (`Command`). Its SQL joins the tables as Crystal's links do
    (separate groups of linked tables are combined with `CROSS JOIN`, as Crystal combines them) and selects the fields
    the report uses: a field counts as used when the report names it outside the table definitions, or Crystal's use
    count says so;
  - every other table has its own dataset, read by no data region: the first table of another group of linked tables
    selects from its group, joined by the group's links; any other table from itself. It selects the columns the
    report uses, or every column (listed) when the report uses none, from its table's data source;
  - data pushed by an application (ADO.NET datasets, `.ttx` field definitions) gets the same joined query;
  - stored procedures and commands with their parameters;
  - SQL expression fields as computed columns;
  - formula fields as calculated fields (per-row formulas) or inline expressions (report-scope formulas);
  - the record selection formula as a dataset filter, and record sorts as detail sort expressions;
  - the record limit as `TOP n`, `LIMIT n` or `FETCH FIRST n ROWS ONLY` on the report's dataset (not with a selection
    filter, a stored procedure, XML, OData or application data, or a command that is not one SELECT);
  - SQL expression fields on a command that is one SELECT: the command is read as a derived table with the expressions
    as computed columns.
- **Formulas**: the formula path is the parser plus `VbExpressionEmitter`. It covers operators, `in` lists and ranges,
  `like` with pattern lists, if/select, string, date and math functions, summaries scoped to groups, running totals as
  `RunningValue`, and range parameters as From/To pairs. Procedural formulas (variables, loops) and Basic-syntax
  formulas become functions in the report's `<Code>`. Median, mode, Nth largest/smallest/most frequent, percentile,
  correlation, covariance and weighted average are computed by `<Code>` functions over the group's values
  (`LookupSet`). A formula the translator cannot express is refused (`FormulaNotTranslatableException`), not guessed.
- **Parameters**: type, prompt, multi-value, nullable, default values (or the values saved with the report), pick
  lists (sorted and labelled as in Crystal), cascading prompts (the dependent pick list's dataset filtered by the parent
  parameter, joined through Crystal's links), hidden linked subreport parameters, range parameters.
- **Report**: author, description, custom properties (subject, keywords, template, last saved by, revision), language.

### Checks before writing

`Validation/RdlChecks.Check`, for every RDL:

1. Every expression is compiled as VB.NET against a stub of the SSRS expression scope (`SsrsExpressionCompiler`). An
   expression that would not compile is repaired (a style property returns to its default, a value is emptied, a sort
   or filter is dropped) and reported.
2. The report's `<Code>` is compiled.
3. Report item, group and dataset names are checked to be unique.
4. The RDL is read back through Bold Reports' RDL object model (`BoldReports.RDL.DOM.ReportDefinition`, from
   `assemblies\BoldReports.WPF.dll`). Every element or attribute it does not know is reported.

### Cross tabs

Neither Crystal API exposes a cross tab's rows, columns and summaries. The extractor recovers them without a database
(`CrossTabRecovery`, in a child process). The legacy print engine (`crpe32.dll`) gives the summaries, the group counts
and the sort order. The report is then rendered once from in-memory placeholder rows, where every field holds a value
unique to it, so Crystal's XML export shows which field each row and column header prints. That render prints one row
and one column of each kind (values, each group's total, the grand total), so its HTML 4.0 export (each cell a div whose
id holds its grid row, column and position in twips) gives each kind's width or height, the cell margin, each summary's
font and alignment per cell kind, the headers' and total labels' fonts, alignment and text, and whether the corner has
grid lines. The XML export of the saved records gives each summary's number format and a number group's header format.

The matrix follows the RDL matrix pattern: a dynamic member per group with its value header; a group's total as a
static member inside the group, before or after the next group (rows kept with the group); the grand totals as
top-level static members; a body row and column per kind, every summary in its own paragraph with its format and font.
Sum, Average, Count and distinct count print 0 where no rows meet, as Crystal does. A date group groups, sorts and prints
by its period (as report groups do). Not carried: summary labels, "percentage of" summaries (shown as the plain value),
a boolean group condition other than "on any change", and the specified sort order (sorted ascending).

### Chart templates

A chart's formatting beyond its chart style lives in a "TIFFGRAPH" document stored encrypted in the `.rpt`. The
runtime's `Template` property is empty. `ChartTemplateRecovery` loads the report in the print engine in a child
process and hooks the engine's calls to the chart engine's in-memory files. It then asks for each chart's template
(`PEGetGraphTemplate`) and reads the plain document. What each record holds was found by changing one record of the
template the print engine loads for a render and comparing Crystal's previews, and by saving reports whose chart style
was changed through the RAS. Decoded and mapped:

| Template | RDL |
|---|---|
| series colours (area records of object 2132, one per series) | `Chart/ChartCustomPaletteColors` (custom palette) |
| chart background (area 1 of object 2007) | `Chart/Style/BackgroundColor` |
| plot area fill (area 3) | `ChartArea/Style/BackgroundColor` (Approximated: RDL's chart area also holds the axes, their labels and titles) |
| plot area frame (line 21 of object 2011) | the value and category axis lines, `ChartAxis/Style/Border` (Approximated: RDL has no frame around the plot alone) |
| legend fill (area 2) and border (line 35) | `ChartLegend/Style/BackgroundColor` and `Border` |
| grid lines shown (flags of the axis records) and their line (line 5 value, 25 category) | `ChartMajorGridLines/Enabled` and `Style/Border` (colour, style, width); minor grid lines, which Crystal draws as short marks at the axis, as `ChartMinorTickMarks` |
| axis label rotation (orientation of the category and value label texts) | `ChartAxis/Angle` with `LabelsAutoFitDisabled` (45, 90, -45 and 270 degrees; 180 degrees and stacked letters have no RDL form). Horizontal category labels, which Crystal turns 45 degrees when they do not fit, are written at 45 degrees (Approximated) |
| what data labels show (value and/or series label) and their number format (none = the plain number) | `ChartDataLabel/Visible`, `UseValueAsLabel` or `Label`, `Style/Format` |
| data label font name, size and colour | `ChartDataLabel/Style` |

A fill or line code 9999 is "no fill"/"no line". Line widths are in 1/100 pt; a line thinner than 0.75pt (one pixel,
as Crystal draws it) is written 0.75pt wide, because Bold Reports draws thinner chart lines faint or not at all. Line styles: solid, dashed, dotted, dash-dot, dash-dot-dot (two other dash lengths are drawn dashed).
A one-value bar chart coloured by category is written as one series per category, stacked (Bold Reports
ignores `DrawSideBySide=False`), so each bar fills its category. Crystal's "show label" shows the series label (the summarized value's name, or the series group's value). The runtime
reports some data-label combinations (series label and value) as an undocumented `ChartDataPoint` number: the template
decides then, and without a template such a value is recorded NoEquivalent.

### Approximations that remain

These are recorded in the ledger as Approximated or NoEquivalent. RDL cannot do better:

- Several outer links into one table are written as one `FROM` chain, and some become `RIGHT OUTER JOIN`. The rows
  kept are the same; the selection formula removes unmatched ones.
- "Hide (drill-down OK)" sections with no visible parent group header stay hidden (RDL has no drill-down view).
- A parameter pick list that also allows typed values becomes a list only.
- "Case-insensitive SQL data": the dataset ignores case for groups, sorts and filters. Comparisons written inside
  formulas stay case-sensitive.
- Charts:
  - multiple pies or doughnuts are one pie per value of the second field, in a tablix column group: one row that grows
    to the right (Crystal fits them in a grid), each with its own legend; proportional sizes are not kept;
  - an exploded largest/smallest slice is drawn joined;
  - pyramid, octagon and cut-corner risers become 3D columns, cylinders and embossed columns;
  - 3D surfaces become 3D areas;
  - stacked and dual-axis radar charts draw unstacked on one axis (a radar is written as RDL's radar with Crystal's
    drawing: lines with markers, or filled areas for a stacked radar, on a circular grid);
  - stacked lines split by a series group draw unstacked;
  - pie size is the plot-area size;
  - the series-axis scale of 3D charts has no RDL setting;
  - a "custom" legend position or layout falls back to the right side and category entries;
  - numeric-axis charts become lines on a numeric axis;
  - the plot area's fill is drawn on RDL's chart area, which also holds the axes, their labels and titles; its frame is
    drawn as the axis lines;
  - horizontal category labels are drawn at 45 degrees (Crystal turns them only when they do not fit);
  - the value axis scale: Crystal computes it when it draws (steps of 1, 2 or 4 times a power of ten, thousands written
    "K"); neither the chart style nor the template holds it, and Bold Reports evaluates no aggregate in an axis property,
    so RDL's automatic scale applies;
  - axis labels turned 180 degrees or stacked one letter per line are drawn horizontal (NoEquivalent).
- A table on another connection has its own data source and dataset, but the report's dataset still joins it in its
  one query (Crystal joins it on the client; RDL cannot join two data sources). This reads the same rows only when one
  connection reaches both databases.
- A group of tables not linked to the others is read by the report's dataset through its `CROSS JOIN` (Crystal's rows);
  the group's own dataset is listed but read by no data region.
- Data pushed by an application (ADO.NET, `.ttx`): RDL has no such connection type. The query joins the tables as
  Crystal does, and the rows must be supplied the same way.
- Justified text aligns left. Rounded box corners are square. "Print at bottom of page" sections print where they
  fall. A horizontal-position (`DeltaX`) formula moves the content by padding, not the border.
- `NextIsNull` is true on the last record. `ScaFormatDate` and `ScaFormatDateTime` give the short date and the general
  date-time forms.
- A field limited to more than one line grows without the limit.
- Credentials are not stored in the RDL; set them for the data source on the report server.

### Mapping ledger

Every extracted property gets one row in `<name>.mapping.csv`: report, element, name, property, Crystal value, status,
RDL target, note. `<name>.mapping-summary.txt` holds the counts per status, the compile and load checks, the
untranslated formulas and the non-mapped properties.

| Status | Meaning |
|---|---|
| Mapped | Carried to an RDL property with the same meaning (an RDL default that matches counts). |
| Approximated | Carried to the closest RDL construct; the note says what differs. |
| NotApplicable | Not report content RDL describes: Crystal engine, designer or printer settings. |
| NoEquivalent | RDL cannot express it; the note says why. |
| Unmapped | No rule handled it: a gap in the converter. |

The mapping share of the verdict counts Unmapped and NoEquivalent as not mapped.

## AI assistant (optional)

With an Anthropic API key, each report that is not 100% goes to the assistant (`tools/AiAssistant`, `RptToRdlAi.exe`,
net8.0). It gets the whole report and everything still wrong. It answers with expressions, VB code, item properties and
RDL text edits. Phases 4-8 then run again in `reports\<report>\ai-N\`: the engine maps the phase-1 extraction again
with `ai-overrides.json` (`ConvertXmlWithResults`, no re-extraction), and every fix is checked like the converter's own.

The loop stops at the first of:

- the report reaches 100%;
- nothing new is proposed;
- `aiStall` (3) attempts bring no gain;
- `aiAttempts` is reached (0 = no limit).

The best measured attempt is kept (fewest checks failed outright, then the highest rate), so a fix that makes things
worse is never delivered. After the batch the assistant writes an assessment. The rates in it are the converter's own.
Settings `ai*` in `studio.settings.ini`: model `claude-opus-5-5`, effort `high`, web search on, images on.

**What is sent to Anthropic**:

- the report definitions: the Crystal report as extracted (sections, objects, formulas, parameters, groups, table,
  field and connection names; passwords are never extracted);
- the RDL files;
- the snapshot images: the Crystal and Bold designs and the first preview pages. **The first preview page shows data
  rows.** `aiImages = false` sends no images;
- the measured results.

No key is ever sent. The console prints this list in one line when the assistant is on. `--no-ai` turns it off for a
run.

**The key** (`console/modules/KeyStore.cs`) comes from the first of these that is set:

1. `"anthropicApiKey"` in the `.env` the console reads (or `"anthropicApiKey"` of the old `BoldLicense.txt`);
2. the `ANTHROPIC_API_KEY` environment variable;
3. the key saved for the Windows user (DPAPI, `%APPDATA%\CrystalReportToSSRSConverter\keys.dat`; `--set-ai-key`).

A run without a path, with the assistant built and no key, asks for one once (hidden) and offers to save it. A skipped
key is remembered and not asked for again; the AI line then says to add `"anthropicApiKey"` to `.env`. `--clear-ai-key`
removes the saved key and the skip. The key is passed only to the `RptToRdlAi` process environment. It is never
printed, logged or written to any file.

The repository tracks only `console/.env.example`, which holds no keys (`KeyStoreTests.TheTrackedKeysTemplateHoldsNoKeys`).
`.env` and the old `BoldLicense.txt` are git-ignored. A build writes one keys file, `.env`: a developer's
`console/.env`, else the template where the folder has no `.env` yet, never over a user's keys.

## Tests

Two xUnit projects, net48 like the engine:

```
dotnet test tests/CrystalReportToSSRSConverterEngine.Tests/CrystalReportToSSRSConverterEngine.Tests.csproj
dotnet test tests/CrystalReportToSSRSConverter.Tests/CrystalReportToSSRSConverter.Tests.csproj
```

- **Engine** (`CrystalReportToSSRSConverterEngine.Tests`). None of these need the Crystal runtime.
  - Port fidelity: the checked-in extraction fixtures (`Fixtures\G01`, `G02`, `G10`, `G11`) are mapped, and every file
    must be byte-identical to the improved tool's golden output (only the random `rd:ReportID` and `rd:DataSourceID`
    GUIDs are blanked first), except the deliberate departures `PortFidelityTests` lists (subreport file names and
    hidden section rectangles, T-071; dataset names, used columns and per-table datasets, T-072).
  - Formula translations, RDL checks, AI overrides, pipeline results, extraction host dispatch, and source rules.
  - Datasets (`MultiDataSetTests`, fixture `Fixtures\Multidataset`, the user's two linked tables, and edited copies:
    an unlinked group, a second connection, a stored procedure, a pick list, a name clash); suppressed sections and
    subreport names (`DistrictSubreportsTests`); cross tabs (`CrossTabTests`).
  - `FormulaPairTests`: 230 Crystal formula / expected RDL pairs (`TestData/formula_pairs.json`) are translated
    standalone. The test fails when exact matches drop below 138 or translations that compile drop below 230. Many
    expectations predate the current emitter (for example, outside a data region a field is now read with
    `First(..., "Table")`), so the floors are a ratchet. Raise them when a change improves the counts; re-baseline a
    pair case by case, never from current output. Per-pair results:
    `--filter FullyQualifiedName~FormulaPairTests --logger "console;verbosity=detailed"`.
- **Console** (`CrystalReportToSSRSConverter.Tests`): settings, verdict rules, design comparison, key store, AI
  assistant requests, and tool project layout.
