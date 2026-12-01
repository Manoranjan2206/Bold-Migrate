---
layout: post
title: Crystal Reports Converter System Requirements | Bold Reports
description: Review the Windows, Crystal Reports runtime, and .NET Framework requirements needed before installing the Bold Reports Crystal Reports to SSRS Converter, and the optional components for the visual checks.
keywords: crystal reports to SSRS converter requirements, crystal reports runtime, .NET Framework 4.8, crystal reports converter prerequisites, Bold Reports converter utility
platform: bold-reports
documentation: ug
---

# Prerequisites for Crystal Report to SSRS Converter

The Crystal Reports to SSRS Converter needs a Windows machine with the SAP Crystal Reports runtime and .NET Framework 4.8 installed. Before you download and install the [Crystal Reports to SSRS Converter](../overview/), confirm that your machine meets the requirements below. The converter relies on the Crystal Reports runtime to read `.rpt` files, so installing it first avoids validation errors during setup.

## What are the system requirements for the Crystal Reports to SSRS Converter?

- **Operating system**: Windows (64-bit recommended).
- **SAP Crystal Reports runtime** (Crystal Reports for .NET Framework runtime, version 13.0.x): Required to read and process `.rpt` files. Download the version that matches your system architecture (x64 or x86) from the [SAP website](https://www.sap.com/products/data-cloud/crystal-reports.html#visual-studio).
- **.NET Framework 4.8 or later**: Required to run the converter. Download it from the [.NET Framework 4.8](https://dotnet.microsoft.com/en-us/download/dotnet-framework/net48) page if it isn't already installed.

## Which optional components improve the checks?

The converter checks each report by drawing the Bold Reports® design and preview and comparing them with Crystal's. These components are optional; without them the conversion still runs, and the report is judged on the checks that could run.

| Component | Used for |
|---|---|
| **Microsoft Edge or Google Chrome** with the **ASP.NET Core Runtime 8.0** or later | Drawing the converted report in the Bold Reports® Report Designer and Report Viewer on this machine, without uploading it anywhere. |
| **Access to the reports' databases** | Comparing the first preview pages of Crystal and Bold Reports® with real data. Without it, the previews are not compared and the report is judged on its mapping, expressions and design. |
| **SQL Server Express LocalDB** | Previewing reports from CSV files (`--data`) when their database cannot be reached. |
| **.NET Runtime 8.0** or later and an **Anthropic API key** | The optional AI assistant. See [Getting Started](../getting-started/#how-do-i-turn-on-the-ai-assistant). |

## What happens if the Crystal Reports runtime is missing?

If the Crystal Reports runtime isn't installed when you launch the installer, setup detects the missing package and displays a validation error with a download link before continuing. See [Download and Installation](../download-and-installation/) for the full flow.

Install the Crystal Reports runtime that matches your system architecture (x64 or x86), and run the converter executable of the same architecture. If they do not match, the converter stops with the message `Crystal Reports runtime bit version mismatch`; run the other executable (`CrystalReportToSSRSConverter.exe` for x64, `CrystalReportToSSRSConverter.x86.exe` for x86).

## Next step

Once your environment meets these requirements, continue to [Download and Installation](../download-and-installation/) to register, download, and install the converter.

## See also

- [Overview](../overview/) - What the Crystal Reports to SSRS Converter does and when to use it.
- [Getting Started](../getting-started/) - How to launch the converter and run bulk or single-file conversions.
- [How to convert Crystal Reports to RDL for Bold Reports®](../../../faq/how-to-convert-crystal-reports-to-rdl-for-bold-reports/) - Other ways to move Crystal Reports to RDL.
