---
layout: post
title: Crystal Reports to SSRS Converter Overview | Bold Reports
description: The Bold Reports Crystal Reports to SSRS Converter migrates Crystal Reports .rpt files to SSRS RDL format, checks every converted report, and tells you which ones are ready to deploy.
keywords: crystal reports to SSRS converter, convert rpt to RDL, crystal reports migration, bulk convert crystal reports, crystal reports to RDL tool, migrate crystal reports to SSRS, Bold Reports converter utility
platform: bold-reports
documentation: ug
---

# Crystal Report to SSRS Converter

The **Crystal Reports to SSRS Converter** is a standalone Bold Reports® utility that reads Crystal Reports (`.rpt`) files with the Crystal Reports runtime and generates equivalent SQL Server Reporting Services (SSRS) Report Definition Language (`.rdl`, RDL 2016) files. It converts the layout, data, formulas, charts, cross tabs, subreports and parameters of each report, then checks the result in Bold Reports® and tells you which reports are ready to deploy and which need a review.

This page introduces the converter and links to the setup and usage guides you need to plan and run a migration.

## What is the Crystal Reports to SSRS Converter?

The Crystal Reports to SSRS Converter is a migration utility that rebuilds a Crystal Reports `.rpt` file as an equivalent RDL report. Crystal Reports and RDL use different report object models, so a `.rpt` file cannot be opened directly in an RDL-based designer. The converter reads every property of the report, maps each one to its RDL equivalent, and writes an RDL report that opens in the Bold Reports® Report Designer or any other RDL-compatible tool.

The converter is intended for one-time or batch migration work rather than ongoing report authoring. Teams typically run it once per report, or once for an entire report library, as part of a planned move away from Crystal Reports.

### What can you do with the Crystal Reports to SSRS Converter?

- Convert a single Crystal Reports file, or a folder of `.rpt` files (subfolders included), in one run.
- Carry over sections, page setup, groups, data sources, datasets, formulas, conditional formatting, charts, cross tabs, maps, pictures, subreports and parameters.
- See, for every report, a conversion percentage and a status: **Converted**, **Accepted**, **Needs review** or **Failed**.
- Open a summary page (`summary.html`) that lists every report with its result and the reason for each report that needs a review.

## What are the key features of the Crystal Reports to SSRS Converter?

### Bulk and single-file conversion

Convert an entire folder of `.rpt` files in one operation, or a single report. A folder is searched with its subfolders, and the folder structure is kept in the output.

### Broad report object coverage

Report and page sections, groups, the details, text and field objects, lines, boxes, pictures, charts, gauges, cross tabs, maps and subreports are mapped to their RDL equivalents. Formulas become RDL expressions or report code, and conditional formatting formulas become expression-based properties. See the [Migration Guide](../migration-guide/) for the full list.

### A checked result for every report

Each converted report is checked before it is delivered: every expression must compile, the RDL must load in Bold Reports®, and the converted design and preview are compared with the Crystal design and preview. The result is a conversion percentage per report, so you know which reports are ready and which to look at first.

### A clean output folder

The output folder holds only the converted `.rdl` files and the `summary.html` page. Reports that need a review are kept apart in a `needs-review` folder. The converter's working files are deleted after each report.

### Online and offline installation

Install the converter using an internet connection and your Bold Reports® account, or use an offline installer with a downloaded unlock key file for environments without direct internet access.

### Optional AI assistant

With an Anthropic API key, an optional AI assistant works on each report that is not converted 100%: it proposes fixes, and the converter checks every fix the same way it checks its own output and keeps only an attempt that improves the result. The assistant is off unless you add a key.

## When should you use the Crystal Reports to SSRS Converter?

Use the converter when you migrate off Crystal Reports, consolidate reporting platforms, run batch migration projects, or modernize older reports.

### Migrating off Crystal Reports

Organizations retiring Crystal Reports in favor of an RDL-based reporting platform use the converter to migrate their existing report library instead of rebuilding reports by hand.

### Consolidating reporting platforms

Teams that standardize on Bold Reports® or another SSRS-compatible platform use the converter to bring Crystal Reports content into that platform alongside reports already authored in RDL.

### Batch migration projects

Migration teams with large report libraries convert an entire folder in a single run, then use the conversion percentage and the `needs-review` folder to prioritize the reports that need attention.

### Report modernization

Teams that want to take advantage of RDL-based tooling, such as the Bold Reports® Report Designer and Report Viewer, use the converter to bring older Crystal Reports content forward instead of leaving it on legacy infrastructure.

## Who should use this guide?

This documentation is intended for:

- Developers and BI engineers responsible for migrating a Crystal Reports library to RDL.
- Report authors who need to understand how each Crystal Reports feature carries over.
- Administrators who install and license the converter in a development or migration environment.
- Migration project leads planning the scope and timeline of a Crystal Reports migration effort.

## What do I need before using the Crystal Reports to SSRS Converter?

Before you run the converter, confirm that your environment meets the [system requirements](../prerequisites/), including the Crystal Reports runtime and .NET Framework 4.8. The [Download and Installation](../download-and-installation/) guide covers the rest.

## What should I review after a conversion?

The converter carries over every Crystal Reports feature that RDL can express. A small number of Crystal behaviors have no RDL equivalent; these are converted to the closest RDL construct or, where nothing equivalent exists, kept as a placeholder, and the report is marked for review.

- Reports marked **Converted** or **Accepted** passed every check. Reports marked **Needs review** are written to the `needs-review` folder with the reason in `summary.html`.
- Some data sources cannot be read by any RDL data provider: OLAP cubes, SAP sources, BusinessObjects universes, PeopleSoft, Java beans, COM providers, Outlook folders, web server logs and the file system. Point their datasets at the same data in Bold Reports®. Data that an application pushes into the report at run time (ADO.NET datasets) must still be supplied the same way.
- A few report settings have no RDL equivalent, such as underlay sections, a page orientation per section, character spacing and justified text.
- The [Migration Guide](../migration-guide/#what-should-you-review-after-conversion) lists every remaining difference.

As with any migration, validate the data and the business logic of converted reports before you deploy them to production.

## Frequently asked questions

### What file formats does the Crystal Reports to SSRS Converter work with?

It reads Crystal Reports (`.rpt`) files and produces RDL 2016 (`.rdl`) files, one for the report and one for each of its subreports.

### Do I need Crystal Reports installed to use the converter?

You need the SAP Crystal Reports runtime installed so the converter can read `.rpt` files. The Crystal Reports designer is not required. See [Prerequisites](../prerequisites/) for supported versions and download links.

### Can I convert an entire folder of reports at once?

Yes. Enter a folder instead of a file, and every `.rpt` file in it and in its subfolders is converted. See [Getting Started](../getting-started/#how-do-i-convert-crystal-reports-files-to-rdl) for the steps.

### Will every Crystal Reports feature convert automatically?

Almost every feature converts automatically, including cross tabs, formula-based groups, Top N and percentage groups, conditional formatting, record selection formulas, record limits, RTF text, cascading prompts, charts (multiple pies included) and subreports. The few Crystal behaviors RDL cannot express are listed in the [Migration Guide](../migration-guide/#what-should-you-review-after-conversion), and every report that depends on one is marked **Needs review**.

### Where can I find errors from a conversion?

The **Conversion result** table in the console shows each report's status and the reason for any report that needs a review. The same results are in `summary.html` in the output folder. Each run also writes a log file in the `Logs` folder of the installation directory.

## Where can I get help with the Crystal Reports to SSRS Converter?

If you run into an issue during download, installation, or conversion, check `summary.html` and the log file in the `Logs` folder first, since they usually identify the report element that caused the problem. For account, licensing, or download issues, sign in to your [Bold Reports® account](https://www.boldreports.com/account/downloads?tab=crystal-beta). For product questions not covered in this guide, contact [Bold Reports® Support](https://support.boldreports.com/).

## See also

- [Prerequisites](../prerequisites/) - System requirements for the Crystal Reports to SSRS Converter.
- [Download and Installation](../download-and-installation/) - Steps to download, license, and install the converter.
- [Getting Started](../getting-started/) - How to launch the converter and run bulk or single-file conversions.
- [Migration Guide](../migration-guide/) - What converts, how it converts, and what to review.
