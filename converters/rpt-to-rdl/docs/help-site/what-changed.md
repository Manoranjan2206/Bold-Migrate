---
title: What changed in the Crystal Reports to SSRS Converter documentation
---

# What changed

This page is for the documentation team, not for publishing. It compares each limitation listed on the current [Migration Guide](https://help.boldreports.com/embedded-reporting/converter-utility/crystal-report-to-ssrs-converter/migration-guide/) with what the converter does now. **Removed** means the limitation no longer applies. **Narrowed** means the feature is converted and only a small, stated difference remains. **Kept** means it is still listed, reworded to say exactly what happens.

## Limitations of the current Migration Guide

| Area | Current limitation | Now | Status |
|---|---|---|---|
| Layout and sections | Keep Together Section is not converted | Converted (section keep together, keep group together) | Removed |
| Layout and sections | Underlay Following Sections not supported | The section prints above the following sections (RDL rows cannot overlap) | Kept |
| Data | Only SQL and XML data sources | SQL Server, Oracle, PostgreSQL, MySQL and MariaDB, DB2 (through ODBC), ODBC, OLE DB, Access, Excel, text, dBASE and XML. Left: OLAP cubes, data pushed by an application, drivers with no RDL provider | Narrowed |
| Data | Record Selection Formula not converted | Converted to a dataset filter (and the group selection formula to a group filter) | Removed |
| Data | XML datasets cannot be converted | Converted to the Bold Reports XML data source. Left: one element path per document | Narrowed |
| Report objects | Text Box Formatting: some properties have no equivalent | Converted, including rotation, HTML text, indents and line spacing. Left: justified text, character spacing, RTF text, line limit | Narrowed |
| Report objects | Box Formatting: Drop Shadow, Rounding, Always Close Border | Drop shadow drawn as a rectangle behind; rounded corners square; close border does not apply in RDL | Kept |
| Report objects | Embedded picture replaced with a placeholder | Converted to embedded images; graphic location formulas converted | Removed |
| Report objects | Cross Tab not converted | Converted to a matrix. Left: summary labels, "percentage of" summaries, specified sort order | Removed |
| Report objects | Text Formatting Formula not converted | Converted to expression-based properties | Removed |
| Report objects | Chart Formatting: default formatting applied | Read from the chart template: colors, fills, borders, grid lines, label rotation, data labels | Removed |
| Report objects | Multiple Pie/Doughnut, Stacked Line, Percentage Line, Horizontal Line, Horizontal Area, 3D Surface, 3D Riser, Gantt, Histogram | Every type converted. Gantt and percentage line converted to RDL range bars and cumulative percentage lines; histogram as binned columns; multiple pies as one pie per value (in one row); stacked lines split by series unstacked; horizontal line and area vertical; 3D surface as 3D area; riser shapes as columns, cylinders, embossed | Narrowed |
| Report objects | Chart Grouping and Top N not converted | Converted (chart groups, Top N, Bottom N with the "others" group) | Removed |
| Report objects | Gauge with multiple data fields: first field only | One pointer per summarized value | Removed |
| Subreports | Local subreport reference needed | Subreports are read from inside the parent .rpt | Removed |
| Subreports | Parent and subreports in the same directory | Not needed | Removed |
| Grouping | Formula-based and conditional grouping not converted | Converted: formula groups, date intervals, specified order with named groups and "others" | Removed |
| Parameters | Default values and range values not converted | Converted: defaults, saved values, range parameters as From and To | Removed |
| Parameters | Multiple datasets for label and value pairs | Pick lists from a database field get their own dataset. Left: a browse field outside the table query, cascading prompt filtering | Narrowed |
| FAQ | Property formulas (formatting, visibility, position) not converted | Converted. Left: formulas on properties RDL sets as fixed values (can grow, keep together and others) | Narrowed |

## Limitations added

These are not on the current Migration Guide. Each one comes from the reasons the converter records as "no equivalent" or "approximated" when it maps a report.

| Area | Limitation | Status |
|---|---|---|
| Data | OLAP cubes: rebuild with the SSAS data source | Not converted |
| Data | SAP sources (Open SQL, InfoSets, BW, ODS, pool and cluster tables), BusinessObjects universes, PeopleSoft, Java beans, COM providers, Outlook folders, web server logs, file system | Not converted |
| Data | ADO.NET datasets and `.ttx` files: the rows must be supplied by the application | Narrowed |
| Data | OData: first page of a paged service only | Narrowed |
| Data | JDBC (through an ODBC data source of the same name), DB2 (through IBM's ODBC driver), an ODBC data source not defined on the conversion machine, Paradox | Narrowed |
| Data | Stored procedure linked to other tables: the procedure only | Not converted |
| Data | SQL expression fields on a stored procedure, XML source, or a command that is not one SELECT | Not converted |
| Data | XML selection on ADO.NET relation keys inside a combined condition | Not converted |
| Data | Tables on different connections joined in one query; several outer links as one chain; MySQL full outer join | Narrowed |
| Data | Record limit | Removed (converted; see below) |
| Layout | Section page orientation (one orientation per report) | Narrowed |
| Layout | New page after N visible groups | Removed (converted; see below) |
| Grouping | Top N or Bottom N as a percentage | Removed (converted; see below) |
| Report objects | OLAP grids, Flash objects (placeholder rectangle); picture data not in the .rpt | Not converted |
| Report objects | Map empty intervals | Narrowed |
| Parameters | Edit masks, minimum and maximum values | Not converted |

## Limitations removed in this round (task T-074)

The converter was changed to remove these limitations, and the pages were updated to match.

| Area | Limitation | Now | Status |
|---|---|---|---|
| Grouping | Top N or Bottom N as a percentage | `TopPercent` / `BottomPercent` group filter; with the others kept, the percentage of the group count rounded up | Removed |
| Layout | New page after N visible groups | A page group puts N groups on each page (counted per outer group when nested) | Removed |
| Data | Record limit | `TOP n`, `LIMIT n` or `FETCH FIRST n ROWS ONLY` in the query; not when the selection is a dataset filter, a stored procedure, XML, OData or application data | Removed |
| Data | SQL expression fields on a SQL command | The command is read as a derived table with the expressions as computed columns (one `SELECT` only) | Removed |
| Parameters | Cascading prompts not filtered | The dependent pick list is filtered by its parent parameter | Removed |
| Charts | Multiple pies and doughnuts drawn as one | One pie or doughnut per value, in a row that grows to the right | Narrowed |
| Report objects | RTF text shown as plain text | Converted to HTML when the report runs (bold, italic, underline, strikethrough, size, color, paragraphs) | Narrowed |
| Charts | Chart footnote drawn at the top (an element Bold Reports does not know) | Drawn at the bottom | Fixed |

**Verification status.** Each change was built with tests (engine tests on extraction fixtures, including a Bold Reports RDL object-model load). Those tests passed in each branch before the merge. After the merge, only the engine and the test project were compiled (0 errors); the tests and the harness gates were not run on the merged code, by request. None of the changes has yet been checked by converting a real `.rpt` and rendering it in Bold Reports. Points not confirmed against Crystal: how Crystal rounds a percentage of groups, and the title and layout of multiple pies.

## Other corrections

| Page | Change |
|---|---|
| Overview | Adds the per-report check, the conversion percentage and the four statuses, the clean output folder and the optional AI assistant. |
| Overview, Migration Guide | "Cross tabs and formula-based grouping have no RDL equivalent" is replaced: both are converted. |
| Prerequisites | ".NET SDK 4.8" is corrected to ".NET Framework 4.8". Adds the optional components: Edge or Chrome with ASP.NET Core Runtime 8.0, database access, SQL Server Express LocalDB, .NET Runtime 8.0 for the AI assistant. Adds the bitness mismatch message. |
| Download and Installation | Adds the contents of the installation folder and the `.env` keys file, in JSON (`licenseKey`, `isOfflineKey`). |
| Getting Started | Rewritten for the current console: the Configuration, Reports to convert, Conversion result, Conversion summary and Output & logs sections; the five stages; the statuses and the conversion percentage; the output folder; command-line options and exit codes; the AI assistant and what it sends. The separate bulk and single-file procedures are merged: the same two questions take a file or a folder. |
| Migration Guide | The pipeline is the five stages with their checks. The supported features are expanded. "Which features are not converted" becomes "What should you review after conversion". |

## Screenshots and images to update

| Image | Why |
|---|---|
| `conversion-pipeline-flow.png` | The pipeline now has five stages, with checks after the mapping. |
| `bulk-file-input-path.png`, `bulk-file-output-path.png`, `single-file-input-path.png`, `single-file-output-path.png` | The questions are now "Crystal report (single file or folder)" and "Save RDL files to (Enter: ConvertedRdl beside it)". One screenshot covers both modes. |
| `bulk-output-console.png`, `single-output-console.png` | The console now shows the Conversion result table, Conversion summary and Output & logs. One screenshot covers both modes. |
| `installation-folder.png` | Check it shows `.env` and the `Dependencies` folder. |

## Points to confirm before publishing

- The AI assistant: confirm that it is to be documented publicly, and the wording of what it sends to Anthropic.
- `--designer online` (and `auto` without Edge, Chrome or the desktop designer) uploads the RDL to the Bold Reports online demo designer. Confirm the wording of the note in Getting Started.
- Whether the installer writes the license key into `.env`, or the user adds it.
