namespace CrystalReportToSSRSConverterEngine.OpenTelemetry
{
    public class LocalOTelFileExporterOptions
    {
        public LocalOTelFileExporterOptions()
        {
            ServiceName = "CrystalReportToSSRSConverterEngine";
            LogFolderName = "Logs";
            MaxFileSizeBytes = 10 * 1024 * 1024;
            MaxBackupFiles = 5;
        }

        public string ServiceName { get; set; }

        public string LogFolderName { get; set; }

        public long MaxFileSizeBytes { get; set; }

        public int MaxBackupFiles { get; set; }
    }
}
