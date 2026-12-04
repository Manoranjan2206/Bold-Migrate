using System;

namespace BoldMigrate.Workers.Protocol
{
    /// <summary>
    /// Host-to-worker request for the Office (Word / PowerPoint) to RDL converter workers.
    /// Serialized as a single JSON document on the worker's stdin.
    /// </summary>
    public sealed class OfficeWorkerRequest
    {
        /// <summary>Protocol version. Currently always 1.</summary>
        public int Protocol { get; set; } = 1;

        /// <summary>Command to run: "convert" or "probe".</summary>
        public string Command { get; set; } = "convert";

        public Guid RunId { get; set; }

        public Guid CatalogItemId { get; set; }

        public Guid CorrelationId { get; set; }

        /// <summary>Absolute path of the staged source .docx/.doc/.pptx/.ppt file.</summary>
        public string InputPath { get; set; } = string.Empty;

        /// <summary>Absolute directory the worker writes its .rdl output into.</summary>
        public string OutputRoot { get; set; } = string.Empty;

        /// <summary>File name (no directory component) for the generated RDL.</summary>
        public string OutputFileName { get; set; } = "converted.rdl";

        /// <summary>Optional data provider for data-bound conversions ("CSV", "ODBC", "OLEDB").</summary>
        public string? DataProvider { get; set; }

        /// <summary>Optional connection string for data-bound conversions. Never logged in clear text.</summary>
        public string? ConnectionString { get; set; }

        /// <summary>Optional absolute path of a CSV file bound during conversion.</summary>
        public string? CsvFilePath { get; set; }

        /// <summary>True when the conversion should bind a data source.</summary>
        public bool IsDataSourcePresent { get; set; }

        /// <summary>Wall-clock budget for the conversion, in seconds.</summary>
        public int TimeoutSeconds { get; set; } = 300;
    }
}
