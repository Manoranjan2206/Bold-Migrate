---
layout: post
title: Crystal Reports to SSRS Converter Quick Start | Bold Reports
description: Launch the Bold Reports Crystal Reports to SSRS Converter, convert Crystal Reports .rpt files to SSRS .rdl files from a single file or a folder, and read the conversion result.
keywords: crystal reports to SSRS converter getting started, convert rpt to RDL, bulk convert crystal reports, single file conversion, run crystal reports converter, Bold Reports converter utility
platform: bold-reports
documentation: ug
---

# Getting Started with Crystal Report to SSRS Converter

The Crystal Reports to SSRS Converter runs in a command window. After [installation](../download-and-installation/), run `CrystalReportToSSRSConverter.exe`, enter a Crystal report file or folder and, optionally, an output folder. The converter converts each `.rpt` file to RDL (`.rdl`), checks the result, and shows a conversion percentage and a status for every report.

To get started quickly with the Crystal Reports to SSRS Converter, watch this video:

<!-- Keep the existing video embed here. -->

## How do I launch the Crystal Reports to SSRS Converter?

Launch the converter from the installation directory, using the executable that matches your Crystal Reports runtime architecture.

1. Open the installation directory.
2. Run the converter application using `Run as Administrator` when it is installed in a protected folder such as `Program Files`. The converter writes its log files to the `Logs` folder of the installation directory.
3. Launch the converter executable that matches your system architecture:
   - `CrystalReportToSSRSConverter.exe` for the 64-bit (x64) Crystal Reports runtime.
   - `CrystalReportToSSRSConverter.x86.exe` for the 32-bit (x86) Crystal Reports runtime.

   ![Crystal Reports to SSRS Converter installation folder with the x64 and x86 executables](/embedded-reporting/assets/converter-utility/images/crystal-report-to-ssrs-converter/installation-folder.png)

The console opens with the **Configuration** section: the Bold Reports® license (it must show **Valid**) and the AI assistant (**Off** unless you add an Anthropic API key; see [How do I turn on the AI assistant?](#how-do-i-turn-on-the-ai-assistant)).

## How do I convert Crystal Reports files to RDL?

The converter asks two questions in the **Reports to convert** section. The same steps convert a single report or a whole folder.

1. **Crystal report (single file or folder)**: enter the path of a `.rpt` file, or of a folder. For a folder, every `.rpt` file in it and in its subfolders is converted, one after the other.
2. **Save RDL files to (Enter: ConvertedRdl beside it)**: enter the output folder, or press Enter to use a `ConvertedRdl` folder inside the input folder (or beside the input `.rpt` file).

The conversion starts as soon as you answer the second question.

<!-- Screenshot to update: the Reports to convert questions. -->
![Crystal report path and output folder entered in the Reports to convert section](/embedded-reporting/assets/converter-utility/images/crystal-report-to-ssrs-converter/bulk-file-input-path.png)

### Follow the conversion

The **Conversion result** section is a table with one row per report. While a report converts, its row shows a progress bar and the percentage done, and the line under the table shows the stage that is running:

`Crystal report analysis › Mapping to RDL › Check generated RDL › Generate report snap › Visual differences`

| Stage | What happens |
|---|---|
| Crystal report analysis | The report is read with the Crystal Reports runtime, and its design and preview are drawn. |
| Mapping to RDL | Every property of the report is mapped to RDL and the `.rdl` files are written. |
| Check generated RDL | Every expression is compiled and run with sample data, and the RDL is loaded in Bold Reports®. |
| Generate report snap | The converted report is drawn in the Bold Reports® Report Designer and Report Viewer. |
| Visual differences | The converted design and preview are compared with Crystal's. |

When a report is done, its row shows its status, its conversion percentage and the time it took:

```
  Conversion result ──────────────────────────────────────────

  ┌───────┬──────────────────────────┬──────────────┬──────────────┬───────┐
  │ #     │ Reports (.rpt)           │ Status       │ Conversion % │ Time  │
  ├───────┼──────────────────────────┼──────────────┼──────────────┼───────┤
  │ ✓ 1/2 │ MultiGroup               │ Converted    │       100.0% │ 00:43 │
  │ ✓ 2/2 │ Territory Sales Analysis │ Converted    │       100.0% │ 00:32 │
  └───────┴──────────────────────────┴──────────────┴──────────────┴───────┘
```

<!-- Screenshot to update: the Conversion result table, the Conversion summary and Output & logs. -->
![Crystal Reports to SSRS Converter console showing the conversion result, the conversion summary and the output](/embedded-reporting/assets/converter-utility/images/crystal-report-to-ssrs-converter/bulk-output-console.png)

### Read the result

| Status | Meaning | Where the RDL files go |
|---|---|---|
| **Converted** | Every check passed: 100%. | The output folder. |
| **Accepted** | Not 100%, but nothing failed, the conversion is at least 95% and the design matches at least 98%. | The output folder. |
| **Needs review** | The RDL was written, but a check failed or the conversion is below the accepted level. The reason is listed under the table. | The `needs-review` folder of the output folder. |
| **Failed** | No RDL could be written. The reason is listed under the table. | None. |

The conversion percentage is the lowest of four measures, so one good measure never hides a poor one:

- **Mapping**: the share of the report's properties carried to RDL.
- **Expressions**: the share of expressions that compile and run in Bold Reports®.
- **Design**: the share of design checks (position, size, font, colors, borders, alignment, text) that match Crystal.
- **Preview**: how alike the first preview pages of Crystal and Bold Reports® are. The previews are compared only when the report's data can be read on this machine; otherwise the summary says so and the report is judged on the other three measures.

After the table, the **Conversion summary** shows the overall percentage, the number of reports converted, needing review and failed, and the total time. **Output & logs** shows where the RDL files, the summary page and the log file are. When the console was started without a path, it then asks whether to convert another report.

### What is in the output folder?

```
ConvertedRdl\
  <report>.rdl                     a converted or accepted report
  <report>\                        a report with subreports: the report and one .rdl per subreport
  <subfolder>\...                  the input's subfolders, kept
  needs-review\...                 the reports that need review, in the same layout
  summary.html                     every report with its status, percentage, time and reason
```

The output folder holds only the RDL files and `summary.html`. The converter's working files (snapshots, extraction and checks) are kept in a temporary folder and deleted after each report. A subreport is linked to its parent by the full path of its `.rdl` file in the output folder, because the Bold Reports® designer and viewer do not look for a subreport by name. When you move the files or publish them to a report server, publish the subreports with the report and update the subreport's report path in the parent report.

## Can I run the converter from the command line?

Yes. Pass the report or folder as the first argument to convert it without the questions, for example in a script:

```
CrystalReportToSSRSConverter.exe "D:\Reports" --out "D:\Reports\ConvertedRdl"
```

| Option | Meaning |
|---|---|
| `--out <folder>` | The output folder. Default: `ConvertedRdl` inside the input folder (or beside the input `.rpt` file). |
| `--data <folder>` | A folder of CSV files (`<table>.csv`) the previews read when a report's database cannot be reached. Can be repeated. |
| `--designer auto\|host\|desktop\|online\|none` | Where the converted report is drawn for the design check. `auto` (the default) uses the designer on this machine (`host`) when Microsoft Edge or Google Chrome is installed, else the desktop Bold Reports® Report Designer when installed, else `online`. `online` uploads the RDL to the Bold Reports® online demo designer. |
| `--no-designer` | The same as `--designer none`. The design is not drawn, so the report needs review. |
| `--verbose` | Print every stage of every report. |
| `--no-ai` | Convert without the AI assistant even when an Anthropic API key is set. |
| `--keys` | Show which keys are set and where each one comes from (never the keys themselves). |
| `-h`, `--help` | Show the usage. |

With a path, the converter exits with code `0` when every report was converted or accepted, `2` when a report needs review or failed, and `1` when the converter could not run (for example, a Crystal Reports runtime of the other architecture).

> **Note:** To keep your reports on this machine, install Microsoft Edge or Google Chrome and the ASP.NET Core Runtime 8.0 so that `auto` uses the local designer, or pass `--designer host`.

## How do I turn on the AI assistant?

The AI assistant is optional and off by default. With an Anthropic API key, it works on each report that is not converted 100%: it proposes fixes to expressions, report code and item properties, the converter checks each fix the same way it checks its own output, and the best attempt is kept, so a fix that makes a report worse is never delivered. After the run, it writes an assessment of the batch.

To turn it on, add your key as `anthropicApiKey` to the `.env` file in the installation directory:

```json
{
  "licenseKey": "<your license key>",
  "isOfflineKey": false,
  "anthropicApiKey": "<your Anthropic API key>"
}
```

You can also set the `ANTHROPIC_API_KEY` environment variable, or save the key for your Windows user with `--set-ai-key` (remove it with `--clear-ai-key`). When the console is started without a path and no key is set, it asks for one once.

> **Important:** When the AI assistant is on, the converter sends the report definitions (the Crystal report as read, without passwords), the converted RDL files, the design and preview snapshots, and the measured results to Anthropic. The first preview page shows data rows. The key itself is never sent, printed or logged. Use `--no-ai` to convert a batch without the assistant.

## Next step

After conversion, review the [Migration Guide](../migration-guide/) to see how each Crystal Reports feature converts and what to check in the reports that need review before you deploy them.

## See also

- [Overview](../overview/) - What the Crystal Reports to SSRS Converter does and when to use it.
- [Download and Installation](../download-and-installation/) - Steps to download, license, and install the converter.
- [How to convert Crystal Reports to RDL for Bold Reports®](../../../faq/how-to-convert-crystal-reports-to-rdl-for-bold-reports/) - Other ways to move Crystal Reports to RDL.
