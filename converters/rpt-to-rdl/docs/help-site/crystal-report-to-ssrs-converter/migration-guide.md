---
layout: post
title: Crystal Reports to SSRS Migration Guide | Bold Reports
description: See how the Crystal Reports to SSRS Converter migration pipeline works, how each Crystal Reports feature converts to RDL, and what to review after conversion.
keywords: crystal reports to SSRS migration, crystal reports conversion, supported crystal reports features, convert rpt to RDL, migrate crystal reports to SSRS, cross tab to matrix, Bold Reports converter utility
platform: bold-reports
documentation: ug
---

# Crystal Report to SSRS Converter Migration Guide

The Crystal Reports to SSRS Converter converts the layout, data, formulas, formatting, charts, cross tabs, maps, subreports and parameters of a Crystal report to RDL, and then checks the result. Use this guide to understand what to expect before you convert reports with the [Crystal Reports to SSRS Converter](../overview/): how the conversion works, how each Crystal Reports feature converts, and the few Crystal behaviors that RDL cannot express.

## How does the Crystal Reports to SSRS migration work?

The converter processes each `.rpt` file through five stages. It reads every property of the report with the Crystal Reports runtime, maps each property to RDL, and then proves the result in Bold Reports® before it delivers the report.

### Conversion pipeline

<!-- Image to update: the pipeline now has the five stages below. -->
![Diagram of the Crystal Reports to SSRS Converter migration pipeline, from reading a .rpt file to the checked .rdl report](/embedded-reporting/assets/converter-utility/images/crystal-report-to-ssrs-converter/conversion-pipeline-flow.png)

| Stage | What happens |
|---|---|
| **Crystal report analysis** | The report is read with the Crystal Reports runtime: every section, object, formula, group, parameter, table, link and connection. Crystal's design and its first preview pages are drawn for the comparison. |
| **Mapping to RDL** | Every property is mapped to its RDL 2016 equivalent and recorded with a status: mapped, approximated (the closest RDL construct), not applicable (a Crystal designer or printer setting), or no equivalent. The report and each subreport are written as `.rdl` files. |
| **Check generated RDL** | Every expression is compiled and run with sample data, the report code is compiled, names are checked to be unique, and the RDL is loaded with the Bold Reports® report object model. An expression that would fail is repaired and reported. |
| **Generate report snap** | The converted report is drawn in the Bold Reports® Report Designer and Report Viewer. |
| **Visual differences** | The design (position and size of every item, fonts, colors, borders, alignment, rotation, text, suppression) and the first preview pages are compared with Crystal's. |

The result is a conversion percentage and a status for each report (**Converted**, **Accepted**, **Needs review** or **Failed**). See [Read the result](../getting-started/#read-the-result).

## Which Crystal Reports features does the converter support?

### Report structure

| Feature | How it converts |
|---|---|
| **Report sections** | Page header and page footer sections become the RDL page header and footer. Report header and footer sections become report body items. Group header, details and group footer sections become the rows of one tablix whose row groups are the Crystal groups. Multiple sections of an area (a, b, c…) are kept in order. |
| **Section formatting** | Suppress (always and by formula), suppress blank section, background color (fixed and by formula), keep together, new page before and after (with their formulas), reset page number after, repeat group header on each page, keep group together, new page after a number of visible groups, and hide (drill-down OK) with a toggle on the parent group header. |
| **Page setup** | Page size, margins and orientation. |
| **Report information** | Author, description, custom properties and report language. |

### Data and connections

| Feature | How it converts |
|---|---|
| **Data sources** | One RDL data source per Crystal connection, with the Bold Reports® data provider that reads the same database: SQL Server, Oracle, PostgreSQL, MySQL and MariaDB, IBM DB2 (through IBM's ODBC driver), ODBC data sources, OLE DB, Microsoft Access, Excel, text and dBASE files, and XML documents. Server, database and logon settings are kept; passwords are never stored in the RDL. |
| **Tables and links** | The report's dataset joins the tables as Crystal's links do (inner and outer joins) and selects the fields the report uses. Tables that are not linked are combined as Crystal combines them. Every other table also gets a dataset of its own. |
| **Stored procedures and commands** | Converted to datasets with their parameters. |
| **SQL expression fields** | Converted to computed columns of the query. On a SQL command that is one `SELECT` statement, the command is read as a derived table and the expressions become its computed columns. |
| **Formula fields** | Converted to calculated fields (per-record formulas) or expressions (summaries and report-level formulas). |
| **Record selection formula** | Converted to a dataset filter. |
| **Group selection formula** | Converted to a filter on the innermost group. |
| **Record sort** | Converted to the sort expressions of the details. |
| **Record limit** ("limit result set") | Converted to a row limit in the query, in the SQL of the database: `TOP n` (SQL Server, Access), `LIMIT n` (MySQL, MariaDB, PostgreSQL) or `FETCH FIRST n ROWS ONLY` (Oracle 12c and later, DB2). |

### Report objects and items

| Feature | How it converts |
|---|---|
| **Text objects** | Converted to text boxes with their paragraphs and text runs: fonts per run, embedded fields with their formats, HTML text, RTF text (converted to HTML when the report runs), indents, line spacing, reading order, rotation, and "suppress embedded field blank lines". |
| **Field objects** | Database, formula, parameter, running total, summary, group name and special fields (page number, print date, record number and others) are converted to text boxes with their expressions and formats, including "suppress if duplicated". |
| **Field headings** | Converted to text boxes with their styling. |
| **Lines and boxes** | Converted to RDL lines and rectangles with their size, position and style, including lines and boxes that span several sections. |
| **Pictures** | Embedded pictures are converted to embedded images. A graphic location formula shows the image it names, and the embedded picture when it is empty. |
| **Blob fields** | Binary data fields (for example, database image columns) are converted to images bound to the field. |
| **Cross tabs** | Converted to a matrix with the row and column groups, the summaries and their formats, subtotals and grand totals, the cell sizes and the style of each cell kind. Date groups group and print by their period. |
| **Charts** | Every Crystal chart type is converted to an RDL chart: bar, line, area, pie, doughnut, 3D riser, 3D surface, XY scatter, radar, bubble, stock, numeric axis, Gantt, funnel and histogram, with their subtypes (side by side, stacked, percent, 3D). Multiple pies and doughnuts become one pie or doughnut per value of the second "on change of" field, each titled with its value. Categories, series, titles, legend, axes, data labels, tool tips and hyperlinks are kept, and the chart's formatting (series colors, background and plot area fills, legend fill and border, grid lines, axis label rotation, data label contents, format and font) is read from the chart template stored in the report. |
| **Chart groups and Top N** | The chart's "on change of" fields become its category and series groups. A chart on a group sorted by a summary (Top N, Bottom N, all groups by summary) shows the same groups as the report, including the "others" group. |
| **Gauges** | Converted to a gauge panel with one pointer per summarized value, the value range and interval, the title and the data value font. |
| **Maps** | Converted to an RDL map bound to the map's place and value fields. |
| **Subreports** | Each subreport is converted to its own `.rdl` file and linked from the parent with its linked parameters. On-demand subreports become drill-through links. Subreports are read from inside the parent `.rpt`, so the original subreport files are not needed. |
| **Hyperlinks** | Website and email links (fixed, or read from a field) are converted to RDL hyperlinks, and links to another Crystal report to drill-through actions. |
| **Document map** | The groups of the report are mapped to the RDL document map. |

### Formatting and conditional formatting

| Feature | How it converts |
|---|---|
| **Fonts, colors and borders** | Font family, size, bold, italic, underline, strikethrough, color, background, the border of each side, alignment, vertical alignment, rotation and tool tip. |
| **Number, currency, date and time formats** | Decimals, thousands separator, negative style, currency symbol and position, rounding, zero handling, reverse sign; date, time and date-time order, separators, day of week, 12- or 24-hour clock and AM/PM; boolean output words. |
| **Conditional formatting formulas** | Formulas on font color, style, size and name, underline and strikethrough, background, border color and style, suppression, alignment, hyperlink, tool tip and display string are converted to RDL expression-based properties. For example, a font color formula such as `If {Orders.Amount} > 100 Then crRed Else crBlack` becomes an expression on the text box's color. |

### Formulas and expressions

Formulas in Crystal syntax and in Basic syntax are converted to RDL expressions: operators, `in` lists and ranges, `like`, `if` and `select`, string, date and math functions, type conversions, summaries scoped to groups, and running totals. Formulas with variables or loops become functions in the report's code. Statistical summaries that RDL has no aggregate for (median, mode, Nth largest, Nth smallest and Nth most frequent, percentile, correlation, covariance, weighted average) are computed by report code over the group's values. A formula that cannot be expressed in RDL is never guessed: it is reported, and the report is marked **Needs review**.

### Grouping and sorting

| Feature | How it converts |
|---|---|
| **Groups** | Groups on a database field or on a formula are converted to RDL row groups with their sort direction. |
| **Date and time grouping** | Daily, weekly, by two weeks, half-monthly, monthly, quarterly, half-yearly and annually; by second, minute or hour; and by AM/PM. |
| **Specified order** | Named groups with their conditions, and the "others" rule (discard, keep together, keep separately). |
| **Group sort by summary** | Top N, Bottom N, Top N percent, Bottom N percent and "sort all groups" by a summary, with the "others" group. |

### Report parameters

Parameters are converted with their type, prompt text, multiple values, null values, default values (or the values saved with the report), and pick lists (static, or read from a database field), sorted and labeled as in Crystal. Cascading prompts are converted: the pick list of a dependent parameter is filtered by the value chosen for its parent parameter. Range parameters are converted to a From and a To parameter. Parameters linked to a subreport are hidden in the subreport.

## What should you review after conversion?

Some Crystal Reports features have no RDL equivalent, because RDL or the Bold Reports® data providers cannot express them. For each one, the converter writes the closest RDL construct, or leaves the item out and says so. It never guesses. The conversion percentage of the report reflects the difference. A report that depends on one of these features is marked **Needs review**, and `summary.html` gives the reason.

The tables below list these features by area. **Not converted** means you must set the item up again in the Bold Reports® Report Designer. Every other row is converted, with the stated difference.

### Report layout and sections

| Feature | What to expect |
|---|---|
| **Underlay following sections** | The section is printed above the sections that follow it, not beneath them: RDL rows cannot overlap. |
| **Print at bottom of page** | The section prints where it falls on the page. |
| **Section page orientation** | RDL uses one page orientation for the whole report: the report's orientation applies to every section. |
| **New page after a number of groups inside another group** | The groups are counted within each instance of the outer group, not per page. For the outermost group, each page holds the number of groups Crystal prints. |
| **Hide (drill-down OK) without a visible parent** | A drill-down section whose parent group header is also hidden stays hidden: RDL has no drill-down view. |

### Data connections and sources

These data sources cannot be read by any RDL data provider. The converter keeps the report's layout and fields, but you must point the dataset at the same data in Bold Reports®:

| Crystal data source | What to do |
|---|---|
| **OLAP cubes** (OLAP connections, Microsoft Analysis Services) | **Not converted.** The cube is read with MDX, not SQL. Rebuild the dataset with the Bold Reports® SSAS data source. |
| **SAP sources** (Open SQL, InfoSets, BW, operational data store, pool and cluster tables) and **BusinessObjects universes** | **Not converted.** RDL has no data provider for them. Rebuild the dataset on the database behind the source, or on a service that exposes it. |
| **PeopleSoft, Java beans, COM data providers** | **Not converted.** RDL has no data provider for them. Point the dataset at the database behind the provider. |
| **Outlook folders, web server logs, the file system** | **Not converted.** RDL has no data provider for them. Export the data to a database or a file Bold Reports® can read. |
| **Data pushed by an application** (ADO.NET datasets, field definition `.ttx` files) | The query is written to join the tables as Crystal does, but RDL has no connection that receives rows from an application. Supply the rows the same way from your application, or point the data source at the database. |

These data sources are converted, with the stated difference:

| Feature | What to expect |
|---|---|
| **OData services** | Read with the Bold Reports® OData data source. Bold Reports® reads only the service's first response, so a service that pages its results gives the first page only. |
| **JDBC connections** | Read through an ODBC data source of the same name, which must be set up for that database on the Bold Reports® server. |
| **IBM DB2** | Read through IBM's ODBC driver, which must be installed on the Bold Reports® server. |
| **ODBC data source not defined on the conversion machine** | The database behind it cannot be identified, so the RDL reads an ODBC data source of the same name. That data source must exist on the Bold Reports® server. |
| **Paradox tables** | No 64-bit ODBC driver reads Paradox tables. Move the data to another database. |
| **XML data sources** | The Bold Reports® XML data source reads one element path of the document. Tables that are not nested on that path are read on their own and cannot be joined as Crystal does. A selection formula that tests the ADO.NET relation keys inside a combined condition is **not converted**. |
| **Stored procedures linked to other tables** | Crystal joins a stored procedure with other tables on the report machine. An RDL dataset reads the procedure only: the links and the other tables' fields are **not converted**. |
| **SQL expression fields in a report on a stored procedure, an XML source, or a command that is not one `SELECT` statement** | **Not converted.** A SQL expression needs a table query or a command that can be read as a derived table (one `SELECT`, without `WITH`, `EXEC`, `SET` or a final `ORDER BY`). Add it as a calculated field. |
| **Tables on different connections** | A table on another connection gets its own data source and dataset, but the report's dataset still joins it in one query. This reads the same rows only when one connection reaches both databases. |
| **Several outer links into one table** | Written as one join chain, where some links become right outer joins. The rows kept are the same. On MySQL, a full outer join must be rewritten as a union of a left and a right join. |
| **Tables not linked to the others** | Combined with every row of the other tables (a cross join), as in Crystal. |
| **Record limit** ("limit result set") | The query reads the first N rows the database returns, as Crystal does. **Not converted** when the record selection formula is a dataset filter (a row limit in the query would cut the rows before the selection), for a stored procedure, for XML, OData or application-supplied data, and for a command that is not one `SELECT` statement. |
| **Credentials** | Passwords are never stored in the RDL. Set the credentials of each data source on the report server. |

### Grouping and sorting

| Feature | What to expect |
|---|---|
| **Top N or Bottom N as a percentage** | When the other groups are discarded, the groups are filtered with `TopPercent` or `BottomPercent`. When they are kept in the "others" group, the number of groups kept is the percentage of the group count, rounded up. |
| **Group, sort or selection formula that cannot be expressed** | The group, sort or filter is reported and left out; see [Formulas](#formulas). |

### Report objects

| Feature | What to expect |
|---|---|
| **Text formatting** | Justified text is aligned left. Character spacing and a limit on the number of lines (the text box grows instead) have no RDL equivalent. Underline and strikethrough together keep the underline. |
| **RTF text** | Converted to HTML when the report runs: paragraphs, line breaks, tabs, bold, italic, underline, strikethrough, font size and color are kept. Font names, paragraph alignment, indents and spacing, tables (cells become tabs), pictures, list numbering and highlighting are not. RTF on a number or date value is shown as plain text. |
| **Box formatting** | Rounded corners are drawn square. A drop shadow is drawn as a dark rectangle behind the object. "Close border on page break" does not apply: RDL draws each page's part of a box. |
| **Conditional formulas on fixed properties** | RDL sets "can grow", "keep together", "suppress if duplicated", "close border on page break" and "drop shadow" only as fixed values, so a formula on one of them is not carried. A horizontal position formula moves the content by padding, not the border. |
| **Objects with no RDL equivalent** | **Not converted.** OLAP grids and Flash objects are kept as a rectangle with their place and border. |
| **Pictures without their data** | **Not converted.** A picture whose image data is not stored in the `.rpt` file is left empty. Add the image in the designer. |
| **Maps with empty intervals** | RDL computes the color ranges from the values and has no setting for empty intervals. |
| **Cross tabs** | Summary labels, "percentage of" summaries (shown as the plain value), group conditions other than "on any change" on a boolean field, and a specified sort order (sorted ascending) are not carried. |
| **Hyperlinks** | Navigation that only exists in the Crystal viewer (for example, to another part of the report) has no RDL action. |

### Charts

| Feature | What to expect |
|---|---|
| **Multiple pies and doughnuts** | One pie or doughnut per value, as in Crystal, but in one row that grows to the right (Crystal fits them in a grid inside the chart frame), and each pie has its own legend. With many values the row can be wider than the page. Multiple proportional pies are all drawn the same size. |
| **3D risers and surfaces** | Pyramid, octagon and cut-corner risers are drawn as 3D columns, cylinders and embossed columns. 3D surfaces are drawn as 3D areas. The series-axis scale of 3D charts has no RDL setting. |
| **Stacked and dual-axis radar, stacked lines** | Radar charts are drawn unstacked on one value axis. Stacked lines split by a series group are drawn unstacked. |
| **Horizontal line and area charts** | Drawn vertical: RDL has no horizontal line or area chart. |
| **Numeric axis charts** | Drawn as lines on a numeric axis. |
| **Histogram** | Drawn as columns that bin the values where the renderer supports it. |
| **Layout details** | An exploded slice is drawn joined. A custom legend position falls back to the right side. Horizontal category labels are drawn at 45 degrees (Crystal turns them only when they do not fit), and labels turned 180 degrees or stacked one letter per line are drawn horizontal. The plot area's fill and frame are drawn on the chart area and the axis lines. The value axis uses RDL's automatic scale. |

### Formulas

| Feature | What to expect |
|---|---|
| **Formulas that cannot be expressed** | A formula, custom function, group or sort condition, or summary that cannot be expressed in RDL is reported with its name, not guessed, and the report needs review. With the AI assistant on, the assistant proposes a translation and the converter checks it. |
| **`NextIsNull`, `ScaFormatDate`, `ScaFormatDateTime`** | `NextIsNull` is true on the last record. `ScaFormatDate` and `ScaFormatDateTime` give the short date and the general date-time forms. |
| **Case-insensitive SQL data** | Groups, sorts and filters ignore case as in Crystal; comparisons written inside formulas stay case-sensitive. |

### Parameters

| Feature | What to expect |
|---|---|
| **Input checks** | Edit masks and minimum and maximum values have no RDL equivalent. |
| **Pick lists that allow typed values** | The parameter offers the list only. |
| **Discrete and range values together** | The parameter takes discrete values. |
| **Pick lists from a field outside the table query** | The list is not created; add a dataset for it in the designer. |
| **Cascading prompts** | The dependent pick list is filtered by its parent, joined through Crystal's table links when the two fields are in different tables. It is listed after its parent but **not filtered** when the parent has no list from the database, is a range parameter, is on another data source, or no link joins the two tables. |

> **Migration Validation Notice:** The converter checks every converted report for compile errors, Bold Reports® compatibility and design differences. As with any migration, validate the data and the business logic of the converted reports before you deploy them to production.

## Frequently asked questions

### Can I convert a Crystal Report that uses subreports?

Yes. Each subreport is converted to its own `.rdl` file and linked from the parent report, with its linked parameters. The subreports are read from inside the parent `.rpt` file, so the original subreport files do not need to be available. On-demand subreports become drill-through links.

### Are cross tabs converted?

Yes. A cross tab is converted to an RDL matrix with its row and column groups, summaries, subtotals, grand totals and cell styles. See [Report objects](#what-should-you-review-after-conversion) for the few cross tab settings that are not carried.

### Are conditional formatting formulas converted?

Yes. Formulas on colors, fonts, borders, background, suppression, alignment, hyperlinks, tool tips and display strings are converted to RDL expressions. Only formulas on properties that RDL sets as fixed values, such as "can grow", are not carried.

### Should I validate a converted report before deploying it to production?

Yes. Reports marked **Converted** or **Accepted** passed every check, but the converter compares only the first preview pages, and only when the report's data can be read on the conversion machine. Validate the data and business logic of every converted report before you deploy it to production.

## See also

- [Overview](../overview/) - What the Crystal Reports to SSRS Converter does and when to use it.
- [Getting Started](../getting-started/) - How to launch the converter and run bulk or single-file conversions.
- [Prerequisites](../prerequisites/) - System requirements for running the converter.
