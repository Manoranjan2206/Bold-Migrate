using System;
using System.Collections.Generic;
using Microsoft.Extensions.Logging;

namespace CrystalReportToSSRSConverterEngine.OpenTelemetry
{
    public static class OTelLogHelper
    {
        private const string ServiceName = "CrystalReportToSSRSConverterEngine";
        private const string DefaultNamespace = "CrystalReportToSSRSConverterEngine";

        public static int ErrorCount = 0;
        public static int WarningCount = 0;

        // Read by the console's summary. The limitation catalog it counted is gone: gaps are now recorded by the
        // mapping ledger (NoEquivalent / Approximated, see RdlResult.Counts).
        public static int LimitationCount = 0;

        public static void LogError(string message, Exception exception, string methodName)
        {
            ErrorCount++;
            Write(LogLevel.Error, "Error", message, null, exception, methodName);
        }

        public static void LogWarning(string message, string methodName)
        {
            WarningCount++;
            Write(LogLevel.Warning, "Warning", message, null, null, methodName);
        }

        public static void LogInformation(string message, string methodName)
        {
            Write(LogLevel.Information, "Information", message, null, null, methodName);
        }

        private static void Write (
            LogLevel logLevel,
            string category,
            string message,
            string suggestion,
            Exception exception,
            string methodName)
        {
            ILogger logger = OTelLoggerSetup.CreateLogger(category);
            var state = new List<KeyValuePair<string, object>>
            {
                new KeyValuePair<string, object>("category", category),
                new KeyValuePair<string, object>("service", ServiceName),
                new KeyValuePair<string, object>("namespace", DefaultNamespace),
                new KeyValuePair<string, object>("method", methodName ?? string.Empty),
                new KeyValuePair<string, object>("report",OTelLoggerSetup.GetCurrentReportName() ?? string.Empty),
                new KeyValuePair<string, object>("suggestion", suggestion ?? string.Empty),
                new KeyValuePair<string, object>("{OriginalFormat}", message ?? string.Empty)
            };

            logger.Log(
                logLevel,
                new EventId(0, category),
                state,
                exception,
                (logState, logException) => message ?? string.Empty);
        }

        public static void ResetTelemetryCounters()
        {
            ErrorCount = 0;
            WarningCount = 0;
            LimitationCount = 0;
        }
    }
}
