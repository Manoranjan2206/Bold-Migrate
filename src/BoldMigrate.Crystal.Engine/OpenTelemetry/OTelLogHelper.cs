using System;
using System.Collections.Generic;
using System.Threading;
using BoldReports.Convertor.CrystalReportToSSRS;
using Microsoft.Extensions.Logging;

namespace CrystalReportToSSRSConverterEngine.OpenTelemetry
{
    public static class OTelLogHelper
    {
        private const string ServiceName = "CrystalReportToSSRSConverterEngine";
        private const string DefaultNamespace = "CrystalReportToSSRSConverterEngine";

        private static int _errorCount;
        private static int _warningCount;
        private static int _limitationCount;

        public static int ErrorCount => Volatile.Read(ref _errorCount);
        public static int WarningCount => Volatile.Read(ref _warningCount);

        // Read by the console's summary. The limitation catalog it counted is gone: gaps are now recorded by the
        // mapping ledger (NoEquivalent / Approximated, see RdlResult.Counts).
        public static int LimitationCount
        {
            get => Volatile.Read(ref _limitationCount);
            set => Interlocked.Exchange(ref _limitationCount, value);
        }

        public static void LogError(string message, Exception exception, string methodName)
        {
            Interlocked.Increment(ref _errorCount);
            Write(LogLevel.Error, "Error", message, null, exception, methodName);
        }

        public static void LogWarning(string message, string methodName)
        {
            Interlocked.Increment(ref _warningCount);
            Write(LogLevel.Warning, "Warning", message, null, null, methodName);
        }

        public static void LogInformation(string message, string methodName)
        {
            Write(LogLevel.Information, "Information", message, null, null, methodName);
        }

        private static void Write(
            LogLevel logLevel,
            string category,
            string message,
            string suggestion,
            Exception exception,
            string methodName)
        {
            string safeMessage = CrystalSecretRedactor.RedactSecrets(message);
            string safeSuggestion = CrystalSecretRedactor.RedactSecrets(suggestion);
            ILogger logger = OTelLoggerSetup.CreateLogger(category);
            var state = new List<KeyValuePair<string, object>>
            {
                new KeyValuePair<string, object>("category", category),
                new KeyValuePair<string, object>("service", ServiceName),
                new KeyValuePair<string, object>("namespace", DefaultNamespace),
                new KeyValuePair<string, object>("method", methodName ?? string.Empty),
                new KeyValuePair<string, object>("report", OTelLoggerSetup.GetCurrentReportName() ?? string.Empty),
                new KeyValuePair<string, object>("suggestion", safeSuggestion),
                new KeyValuePair<string, object>("{OriginalFormat}", safeMessage)
            };

            logger.Log(
                logLevel,
                new EventId(0, category),
                state,
                exception,
                (logState, logException) => safeMessage);
        }

        public static void ResetTelemetryCounters()
        {
            Interlocked.Exchange(ref _errorCount, 0);
            Interlocked.Exchange(ref _warningCount, 0);
            Interlocked.Exchange(ref _limitationCount, 0);
        }
    }
}
