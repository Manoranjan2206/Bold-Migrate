using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Logging;
using OpenTelemetry;
using OpenTelemetry.Logs;

namespace CrystalReportToSSRSConverterEngine.OpenTelemetry
{
    public class LocalOTelFileExporter : BaseExporter<LogRecord>
    {
        private readonly object syncRoot = new object();
        private readonly LocalOTelFileExporterOptions options;
        public readonly string logFolderPath;
        public static string logFilePath;
        
        public LocalOTelFileExporter(LocalOTelFileExporterOptions options)
        {
            this.options = options ?? new LocalOTelFileExporterOptions();

            string basePath = AppDomain.CurrentDomain.BaseDirectory;
            string folderName = string.IsNullOrWhiteSpace(this.options.LogFolderName) ? "Logs" : this.options.LogFolderName;
            this.logFolderPath = Path.Combine(basePath, folderName);

            Directory.CreateDirectory(logFolderPath);
            
            // Initialize with a single log file based on current timestamp
            // This file will be used for all logs during the application lifetime
            logFilePath = GetLogFilePath();
        }

        public override ExportResult Export(in Batch<LogRecord> batch)
        {
            lock (syncRoot)
            {
                try
                {
                    foreach (LogRecord logRecord in batch)
                    {
                        RotateIfRequired();
                        string logLine = FormatLogRecord(logRecord) + Environment.NewLine;
                        File.AppendAllText(logFilePath, logLine, Encoding.UTF8);
                    }
                }
                catch (Exception ex)
                {
                    System.Diagnostics.Debug.WriteLine("Error writing to log file: " + ex.Message);
                }
            }

            return ExportResult.Success;
        }

        private string FormatLogRecord(LogRecord logRecord)
        {
            IDictionary<string, object> attributes = GetAttributes(logRecord);
            string traceId = GetTraceId(logRecord);
            string spanId = GetSpanId(logRecord);
            string level = logRecord.LogLevel.ToString();
            string report_name = GetAttribute(attributes, "report", string.Empty);
            string category = GetAttribute(attributes, "category", string.Empty);
            string nameSpace = GetAttribute(attributes, "namespace", string.Empty);
            string method = GetAttribute(attributes, "method", string.Empty);
            string message = BoldReports.Convertor.CrystalReportToSSRS.CrystalSecretRedactor.RedactSecrets(GetMessage(logRecord));
            string suggestion = BoldReports.Convertor.CrystalReportToSSRS.CrystalSecretRedactor.RedactSecrets(GetAttribute(attributes, "suggestion", string.Empty));
            string exceptionText = logRecord.Exception == null ? null : BoldReports.Convertor.CrystalReportToSSRS.CrystalSecretRedactor.RedactSecrets(logRecord.Exception.ToString());

            var logObject = new Dictionary<string, object>
            {
                { "timestamp", ToIsoTimestamp(logRecord.Timestamp) },
                { "trace_id", traceId },
                { "span_id", spanId },
                { "report_name", report_name },
                { "category", category },
                { "level", level },
                { "namespace", nameSpace },
                { "message", message }
            };

            // For Error logs, exclude suggestion
            if (logRecord.LogLevel != LogLevel.Error)
            {
                logObject["suggestion"] = suggestion;
            }

            // For Warning logs, exclude method and exception
            if (logRecord.LogLevel != LogLevel.Warning)
            {
                logObject["method"] = method;
                logObject["exception"] = exceptionText;
            }

            return JsonSerializer.Serialize(logObject);
        }

        private static IDictionary<string, object> GetAttributes(LogRecord logRecord)
        {
            var attributes = new Dictionary<string, object>(StringComparer.OrdinalIgnoreCase);

            if (logRecord.Attributes == null)
            {
                return attributes;
            }

            foreach (KeyValuePair<string, object> attributeItem in logRecord.Attributes)
            {
                attributes[attributeItem.Key] = attributeItem.Value;
            }

            return attributes;
        }

        private static string GetAttribute(IDictionary<string, object> attributes, string key, string defaultValue)
        {
            object value;
            if (!attributes.TryGetValue(key, out value) || value == null)
            {
                return defaultValue;
            }

            return value.ToString();
        }

        private static string GetMessage(LogRecord logRecord)
        {
            if (!string.IsNullOrWhiteSpace(logRecord.FormattedMessage))
            {
                return logRecord.FormattedMessage;
            }

            return logRecord.Body == null ? string.Empty : logRecord.Body.ToString();
        }

        private static string GetTraceId(LogRecord logRecord)
        {
            if (logRecord.TraceId != default(ActivityTraceId))
            {
                return logRecord.TraceId.ToHexString();
            }

            return Activity.Current == null ? string.Empty : Activity.Current.TraceId.ToHexString();
        }

        private static string GetSpanId(LogRecord logRecord)
        {
            if (logRecord.SpanId != default(ActivitySpanId))
            {
                return logRecord.SpanId.ToHexString();
            }

            return Activity.Current == null ? string.Empty : Activity.Current.SpanId.ToHexString();
        }

        private static string ToIsoTimestamp(DateTime timestamp)
        {
            DateTime utcTimestamp = timestamp.Kind == DateTimeKind.Utc ? timestamp : timestamp.ToUniversalTime();
            return utcTimestamp.ToString("yyyy-MM-ddTHH:mm:ss.fffZ", CultureInfo.InvariantCulture);
        }

        private string GetLogFilePath()
        {
            // Generate timestamp once at exporter initialization
            // This ensures a single log file for all reports throughout the application lifetime
            string timestamp = DateTime.Now.ToString("yyyyMMdd_HHmmss", CultureInfo.InvariantCulture);
            return Path.Combine(logFolderPath, "log_" + timestamp + ".json");
        }

        private void RotateIfRequired()
        {
            if (options.MaxFileSizeBytes <= 0 || !File.Exists(logFilePath))
            {
                return;
            }

            var fileInfo = new FileInfo(logFilePath);
            if (fileInfo.Length < options.MaxFileSizeBytes)
            {
                return;
            }

            int backupCount = Math.Max(options.MaxBackupFiles, 0);
            if (backupCount == 0)
            {
                File.WriteAllText(logFilePath, string.Empty, Encoding.UTF8);
                return;
            }

            string oldestBackup = GetBackupPath(backupCount);
            if (File.Exists(oldestBackup))
            {
                File.Delete(oldestBackup);
            }

            for (int backupIndex = backupCount - 1; backupIndex >= 1; backupIndex--)
            {
                string source = GetBackupPath(backupIndex);
                string destination = GetBackupPath(backupIndex + 1);

                if (File.Exists(source))
                {
                    File.Move(source, destination);
                }
            }

            File.Move(logFilePath, GetBackupPath(1));
        }

        private string GetBackupPath(int backupIndex)
        {
            string directory = Path.GetDirectoryName(logFilePath);
            string fileName = Path.GetFileNameWithoutExtension(logFilePath);
            string extension = Path.GetExtension(logFilePath);

            return Path.Combine(directory, fileName + "." + backupIndex + extension);
        }
    }
}
