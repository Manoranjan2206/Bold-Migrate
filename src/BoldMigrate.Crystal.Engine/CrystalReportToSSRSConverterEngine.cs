using System;
using System.Globalization;
using System.IO;
using System.Collections.Generic;
using System.Linq;
using BoldReports.Convertor.CrystalReportToSSRS.Formula;
using CrystalReportToSSRSConverterEngine.OpenTelemetry;

namespace BoldReports.Convertor.CrystalReportToSSRS
{
    /// <summary>
    /// Provides the public entry point and console presentation helpers for converting
    /// Crystal Reports (.rpt) files into SSRS report definition (.rdl) files.
    /// </summary>
    public class CrystalReportToSSRSConverterEngine
    {
        private const int SerialNumberWidth = 5;
        private const int FilePathWidth = 40;
        private const int StatusWidth = 10;
        private const int TotalTableWidth = 110; // SerialNumberWidth + 3 + FilePathWidth + 3 + FilePathWidth + 3 + StatusWidth
        private const string ColumnSeparator = " | ";
        private const string NotAvailable = "N/A";

        /// <summary>
        /// Gets or sets the shared row counter used to number rows in the conversion results table.
        /// </summary>
        public static int ConversionRowCounter = 0;

        /// <summary>
        /// Gets or sets whether conversion may proceed without a valid Bold Reports license.
        /// The host (<c>ReportJob</c>, driven by the worker) sets this because the worker has
        /// already probed the license and warned; a license is recommended, not required, and an
        /// evaluation must be able to convert without one. The default stays <c>false</c> so a
        /// direct library or CLI caller still gets the explicit abort it had before.
        /// </summary>
        public bool AllowUnlicensed { get; set; }

        /// <summary>
        /// Validates the Bold Reports license using the BoldLicenseProvider API.
        /// </summary>
        /// <returns>True when the license is valid; otherwise false.</returns>
        public virtual bool LicenseValidation()
        {
            bool isValue = Bold.Licensing.BoldLicenseProvider.ValidateLicense(Bold.Licensing.BoldPlatform.BoldReports, out string boldMessage);

            if (!isValue)
            {
                Console.WriteLine("Error: " + boldMessage);
            }

            return isValue;
        }

        /// <summary>
        /// Converts the specified Crystal Reports (.rpt) file to an SSRS report definition (.rdl) file.
        /// </summary>
        /// <param name="rptFilePath">The path to the source .rpt report file.</param>
        /// <param name="rdlOutputPath">The path where the generated .rdl file will be written.</param>
        public void Convert(string rptFilePath, string rdlOutputPath)
        {
            ConvertWithResults(rptFilePath, rdlOutputPath);
        }

        /// <summary>
        /// Converts the specified .rpt file: extracts every property with the Crystal runtime, maps every property to
        /// RDL, compiles and repairs the expressions, checks the RDL and writes it. Next to <paramref name="rdlOutputPath"/>
        /// it writes one RDL per subreport (&lt;name&gt;_&lt;Subreport&gt;.rdl), &lt;name&gt;.mapping.csv,
        /// &lt;name&gt;.mapping-summary.txt and the extraction under an <c>extraction</c> folder.
        /// </summary>
        /// <param name="rptFilePath">The path to the source .rpt report file.</param>
        /// <param name="rdlOutputPath">The path where the main report's .rdl file will be written.</param>
        /// <returns>One result per RDL file written: the main report first, then each subreport.</returns>
        /// <exception cref="InvalidOperationException">The Crystal runtime is missing, or no RDL could be written.</exception>
        public IReadOnlyList<RdlResult> ConvertWithResults(string rptFilePath, string rdlOutputPath)
        {
            if (!LicenseValidation() && !AllowUnlicensed)
            {
                throw new CrystalConversionAbortException("LIC-001", "The Bold Reports license is not valid.");
            }

            string rdlPath = Path.GetFullPath(rdlOutputPath);
            var pipeline = new Pipeline(Path.GetDirectoryName(rdlPath), BoldAssemblyPath)
            {
                WriteAiContext = WriteAiContext,
                DataFolders = DataFolders?.ToList(),
                MarkerStyle = MarkerStyle,
                EventSink = EventSink,
            };
            pipeline.ConvertRpt(Path.GetFullPath(rptFilePath), string.Empty, Path.GetFileNameWithoutExtension(rdlPath));
            LastLedger = pipeline.LastLedger;
            if (pipeline.Results.Count == 0)
                throw new InvalidOperationException("No RDL was written for '" + rptFilePath + "': the extraction produced no report XML.");

            LogCheckFailures(pipeline.Results);
            ConversionRowCounter++;
            PrintConversionRow(ConversionRowCounter, rptFilePath, rdlOutputPath, "SUCCESS", ConsoleColor.Green);
            return pipeline.Results;
        }

        /// <summary>
        /// When true, the conversions of this instance also write &lt;name&gt;.ai-context.json next to the RDL: the
        /// report's fields, parameters, groups and formulas as Crystal and RDL name them, for the AI assistant.
        /// </summary>
        public bool WriteAiContext { get; set; }

        /// <summary>
        /// Controls how untranslated formulas are represented in the generated RDL: "None" (default, preserves golden parity with =Nothing),
        /// "Annotation" (=Nothing with rd:BoldMigrateMarker attribute), or "Visible" (visible [BOLDMIGRATE: ...] text placeholder with rd:BoldMigrateMarker).
        /// </summary>
        public string MarkerStyle { get; set; } = "None";

        /// <summary>Optional sink for streaming conversion phase, log, finding, and artifact events.</summary>
        public IConversionEventSink EventSink { get; set; }

        internal Model.Ledger LastLedger { get; private set; }

        /// <summary>
        /// Folders where a data file the report reads (Excel workbook, Access database, XML document) is looked for when
        /// it is not at the path the report stores (the designer's machine): the RDL then reads the file of the same name
        /// found there. <see cref="ConvertWithResults"/> looks in the .rpt's own folder before these.
        /// </summary>
        public IList<string> DataFolders { get; set; }

        /// <summary>
        /// Maps an extraction XML that an earlier conversion wrote (&lt;name&gt;.report.xml under its <c>extraction</c>
        /// folder) again, without reading the .rpt: with the AI assistant's fixes from <paramref name="aiOverridesPath"/>
        /// (formula and text expressions, custom functions, expression replacements, item properties, RDL text edits and
        /// property decisions), each checked like the converter's own output. Writes the same files as
        /// <see cref="ConvertWithResults"/> next to <paramref name="rdlOutputPath"/>; the console lines start with
        /// "AI fix" for each fix applied.
        /// </summary>
        /// <param name="extractionXmlPath">The &lt;name&gt;.report.xml (its .assets folder next to it).</param>
        /// <param name="rdlOutputPath">The path where the main report's .rdl file will be written.</param>
        /// <param name="aiOverridesPath">The fixes (ai-overrides.json), or null for none.</param>
        /// <returns>One result per RDL file written: the main report first, then each subreport.</returns>
        /// <exception cref="InvalidOperationException">The license is not valid, or no RDL could be written.</exception>
        /// <exception cref="FileNotFoundException">The extraction XML or the overrides file does not exist.</exception>
        public IReadOnlyList<RdlResult> ConvertXmlWithResults(string extractionXmlPath, string rdlOutputPath, string aiOverridesPath)
        {
            // Thrown, not Terminate: a library must not end the process of a batch (D5).
            if (!LicenseValidation() && !AllowUnlicensed)
                throw new CrystalConversionAbortException("LIC-001", "The Bold Reports license is not valid.");

            IReadOnlyList<RdlResult> results = MapXml(extractionXmlPath, rdlOutputPath, aiOverridesPath, WriteAiContext, BoldAssemblyPath, DataFolders, MarkerStyle, out Model.Ledger ledger, EventSink);
            LastLedger = ledger;
            LogCheckFailures(results);
            return results;
        }

        /// <summary>
        /// <see cref="ConvertXmlWithResults"/> without the license check; <paramref name="boldAssembly"/> null skips the
        /// Bold Reports load check.
        /// </summary>
        internal static IReadOnlyList<RdlResult> MapXml(string extractionXmlPath, string rdlOutputPath, string aiOverridesPath, bool writeAiContext, string boldAssembly,
                                                        IList<string> dataFolders = null)
        {
            return MapXml(extractionXmlPath, rdlOutputPath, aiOverridesPath, writeAiContext, boldAssembly, dataFolders, "None", out _, null);
        }

        internal static IReadOnlyList<RdlResult> MapXml(string extractionXmlPath, string rdlOutputPath, string aiOverridesPath, bool writeAiContext, string boldAssembly,
                                                        IList<string> dataFolders, string markerStyle, out Model.Ledger ledger, IConversionEventSink eventSink = null)
        {
            foreach (string file in new[] { extractionXmlPath, aiOverridesPath }.Where(f => f != null && !File.Exists(f)))
                throw new FileNotFoundException("Not found: " + file, file);

            string rdlPath = Path.GetFullPath(rdlOutputPath);
            var pipeline = new Pipeline(Path.GetDirectoryName(rdlPath), boldAssembly)
            {
                Overrides = Mapping.AiOverrides.Load(aiOverridesPath),
                WriteAiContext = writeAiContext,
                DataFolders = dataFolders?.ToList(),
                MarkerStyle = string.IsNullOrWhiteSpace(markerStyle) ? "None" : markerStyle,
                EventSink = eventSink,
            };
            pipeline.ConvertXml(Path.GetFullPath(extractionXmlPath), Path.GetDirectoryName(rdlPath), Path.GetFileNameWithoutExtension(rdlPath));
            ledger = pipeline.LastLedger;
            if (pipeline.Results.Count == 0)
                throw new InvalidOperationException("No RDL was written for '" + extractionXmlPath + "': the XML has no MainReport.");
            return pipeline.Results;
        }

        /// <summary>
        /// The Bold Reports RDL object model the written RDL is read back through: the engine's own reference, the
        /// repository's version-locked assemblies\BoldReports-15.1.17\BoldReports.Web.dll -- the same version
        /// BoldMigrate.Api ships, so a report confirmed here is confirmed against the engine customers run.
        /// </summary>
        internal static string BoldAssemblyPath => typeof(BoldReports.RDL.DOM.ReportDefinition).Assembly.Location;

        /// <summary>Reports what the checks before writing had to repair or could not confirm.</summary>
        private static void LogCheckFailures(IEnumerable<RdlResult> results)
        {
            foreach (RdlResult result in results)
            {
                string file = Path.GetFileName(result.RdlPath);
                foreach (RdlExpressionFailure failure in result.Checks.ExpressionFailures)
                    OTelLogHelper.LogWarning(file + ": expression at " + failure.Location + " did not compile (" + failure.Error + "); repair: " + failure.Repair, nameof(ConvertWithResults));
                if (result.Checks.CodeError != null)
                    OTelLogHelper.LogWarning(file + ": report code does not compile: " + result.Checks.CodeError, nameof(ConvertWithResults));
                if (result.Checks.BoldChecked && result.Checks.BoldError != null)
                    OTelLogHelper.LogWarning(file + ": Bold Reports could not load the RDL: " + result.Checks.BoldError, nameof(ConvertWithResults));
            }
        }

        /// <summary>
        /// Writes colored text to the console while restoring the previous foreground color afterwards.
        /// </summary>
        /// <param name="text">The text to write to the console.</param>
        /// <param name="color">The <see cref="ConsoleColor"/> to apply to the text.</param>
        /// <param name="newLine">When true, appends a line terminator; otherwise writes inline.</param>
        public static void WriteColor(string text, ConsoleColor color, bool newLine = true)
        {
            var previousColor = Console.ForegroundColor;
            Console.ForegroundColor = color;
            try
            {
                if (newLine)
                    Console.WriteLine(text);
                else
                    Console.Write(text);
            }
            finally
            {
                Console.ForegroundColor = previousColor;
            }
        }

        /// <summary>
        /// Displays a single conversion result as a borderless table row.
        /// Format: S.No | Source File | Output File | Status.
        /// </summary>
        /// <param name="rowNumber">The 1-based sequential number of the row in the conversion table.</param>
        /// <param name="rptFilePath">The source .rpt file path. Must not be null.</param>
        /// <param name="rdlOutputPath">The output .rdl file path; null or empty renders as "N/A".</param>
        /// <param name="status">The textual conversion status (e.g. "SUCCESS", "FAILED").</param>
        /// <param name="statusColor">The <see cref="ConsoleColor"/> used to render the status text.</param>
        public static void PrintConversionRow(int rowNumber, string rptFilePath, string rdlOutputPath, string status, ConsoleColor statusColor)
        {
            if (rptFilePath == null)
                throw new ArgumentNullException(nameof(rptFilePath));

            string rptFileName = Truncate(Path.GetFileName(rptFilePath), FilePathWidth);
            bool hasOutput = !string.IsNullOrEmpty(rdlOutputPath);
            string rdlFileName = hasOutput
                ? Truncate(Path.GetFileName(rdlOutputPath), FilePathWidth)
                : NotAvailable;

            // Clean table row without borders - columns: S.No | Source File | Output File | Status
            WriteColor(rowNumber.ToString(CultureInfo.InvariantCulture).PadRight(SerialNumberWidth), ConsoleColor.White, false);
            WriteColor(ColumnSeparator, ConsoleColor.DarkGray, false);
            WriteColor(rptFileName.PadRight(FilePathWidth), ConsoleColor.White, false);
            WriteColor(ColumnSeparator, ConsoleColor.DarkGray, false);
            WriteColor(rdlFileName.PadRight(FilePathWidth), hasOutput ? ConsoleColor.Gray : ConsoleColor.Yellow, false);
            WriteColor(ColumnSeparator, ConsoleColor.DarkGray, false);
            WriteColor((status ?? string.Empty).PadRight(StatusWidth), statusColor);
        }

        /// <summary>
        /// Prints the header row of the conversion results table and resets <see cref="ConversionRowCounter"/> to zero.
        /// </summary>
        public static void PrintConversionTableHeader()
        {
            // Header row
            Console.WriteLine();
            WriteColor("S.No".PadRight(SerialNumberWidth), ConsoleColor.Cyan, false);
            WriteColor(ColumnSeparator, ConsoleColor.DarkGray, false);
            WriteColor("SOURCE FILE (.rpt)".PadRight(FilePathWidth), ConsoleColor.Cyan, false);
            WriteColor(ColumnSeparator, ConsoleColor.DarkGray, false);
            WriteColor("OUTPUT FILE (.rdl)".PadRight(FilePathWidth), ConsoleColor.Cyan, false);
            WriteColor(ColumnSeparator, ConsoleColor.DarkGray, false);
            WriteColor("STATUS".PadRight(StatusWidth), ConsoleColor.Cyan);

            // Separator line
            WriteColor(new string('-', TotalTableWidth), ConsoleColor.DarkGray);
            ConversionRowCounter = 0;
        }

        /// <summary>
        /// Truncates a file name with an ellipsis prefix when it exceeds the supplied maximum length.
        /// </summary>
        /// <param name="fileName">The file name to truncate. Returns empty string when null.</param>
        /// <param name="maxLength">The maximum allowed length for the returned string.</param>
        /// <returns>The truncated file name, or the original when it fits within the limit.</returns>
        private static string Truncate(string fileName, int maxLength)
        {
            if (string.IsNullOrEmpty(fileName))
                return string.Empty;
            return fileName.Length > maxLength
                ? "..." + fileName.Substring(fileName.Length - (maxLength - 3))
                : fileName;
        }
    }
}
