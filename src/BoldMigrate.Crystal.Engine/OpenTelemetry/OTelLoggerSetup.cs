using System.Diagnostics;
using System.Threading;
using Microsoft.Extensions.Logging;
using OpenTelemetry;
using OpenTelemetry.Logs;
using OpenTelemetry.Trace;

namespace CrystalReportToSSRSConverterEngine.OpenTelemetry
{
    public static class OTelLoggerSetup
    {
        private static readonly object syncRoot = new object();
        private static ILoggerFactory loggerFactory;
        private static TracerProvider tracerProvider;
        private static readonly AsyncLocal<string> currentReportName = new AsyncLocal<string>();

        public static readonly ActivitySource ActivitySource = new ActivitySource("CrystalReportToSSRSConverterEngine");

        public static ILoggerFactory Initialize(LocalOTelFileExporterOptions exporterOptions = null)
        {
            if (loggerFactory != null)
            {
                return loggerFactory;
            }

            lock (syncRoot)
            {
                if (loggerFactory != null)
                {
                    return loggerFactory;
                }

                LocalOTelFileExporterOptions localOptions = exporterOptions ?? new LocalOTelFileExporterOptions();

                // Initialize TracerProvider to enable ActivitySource to create Activities with valid TraceIds and SpanIds
                // Without a TracerProvider subscribed to the ActivitySource, StartActivity() returns null
                tracerProvider = Sdk.CreateTracerProviderBuilder()
                    .AddSource("CrystalReportToSSRSConverterEngine")
                    .Build();

                loggerFactory = LoggerFactory.Create(builder =>
                {
                    builder.SetMinimumLevel(LogLevel.Information);
                    builder.AddOpenTelemetry(logging =>
                    {
                        logging.IncludeFormattedMessage = true;
                        logging.ParseStateValues = true;
                        logging.AddProcessor(new SimpleLogRecordExportProcessor(new LocalOTelFileExporter(localOptions)));
                    });
                });

                return loggerFactory;
            }
        }

        public static ILogger CreateLogger(string categoryName)
        {
            return Initialize().CreateLogger(string.IsNullOrWhiteSpace(categoryName) ? "CrystalReportToSSRSConverterEngine" : categoryName);
        }

        public static string GetCurrentReportName()
        {
            return currentReportName.Value;
        }

        public static void SetCurrentReportName(string reportName)
        {
            currentReportName.Value = reportName;
        }

        public static void ClearCurrentReportName()
        {
            currentReportName.Value = null;
        }

        public static void Shutdown()
        {
            lock (syncRoot)
            {
                if (loggerFactory != null)
                {
                    loggerFactory.Dispose();
                    loggerFactory = null;
                }

                if (tracerProvider != null)
                {
                    tracerProvider.Dispose();
                    tracerProvider = null;
                }
            }
        }
    }
}
