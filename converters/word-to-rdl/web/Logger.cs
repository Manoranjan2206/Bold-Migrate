using log4net;
using log4net.Appender;
using log4net.Config;
using log4net.Layout;
using Newtonsoft.Json;

public static class LoggerManager
{
    private static readonly ILog _log = LogManager.GetLogger(typeof(LoggerManager));

    public static void SetLogFilePath()
    {
        XmlConfigurator.Configure(new FileInfo("../../../LoggerConfig.xml"));
    }

    public static void LogError(String error)
    {
        SetLogFilePath();
        _log.Error(error);
    }

    public static void LogDetails(String guid, String logFilePath, String startTime, String endTime, String status)
    {
        LogEntry _logEntry = new LogEntry
        {
            StartDateTime = startTime,
            EndDateTime = endTime,
            Status = status
        };

        _logEntry.StartDateTime = startTime;
        _logEntry.EndDateTime = endTime;
        _logEntry.Status = status;

        if (System.IO.File.Exists(logFilePath))
        {
            string json = File.ReadAllText(logFilePath);
            Dictionary<string, LogEntry> logDictionary = JsonConvert.DeserializeObject<Dictionary<string, LogEntry>>(json);

            if (logDictionary != null)
            {
                logDictionary.Add(guid, _logEntry);
            }

            string updatedJson = JsonConvert.SerializeObject(logDictionary, Formatting.Indented);
            File.WriteAllText(logFilePath, updatedJson);
        }
        else
        {
            List<LogEntry> initialLog = new List<LogEntry>();
            initialLog.Add(_logEntry);
            var logDictionary = new Dictionary<string, LogEntry>();
            logDictionary.Add(guid, _logEntry);
            string initialJson = JsonConvert.SerializeObject(logDictionary, Formatting.Indented);
            File.WriteAllText(logFilePath, initialJson);
        }

        _logEntry.Dispose();
    }

    public static void LogErrorJSON(String guid, String error, String logFilePath)
    {
        string json = File.ReadAllText(logFilePath);
        Dictionary<string, LogEntry> logDictionary = JsonConvert.DeserializeObject<Dictionary<string, LogEntry>>(json);
        if (logDictionary != null && logDictionary.ContainsKey(guid))
        {
            logDictionary[guid].ErrorLog = error;
            string updatedJson = JsonConvert.SerializeObject(logDictionary, Formatting.Indented);
            File.WriteAllText(logFilePath, updatedJson);
        }
    }

    public static void LogWarn(String warn)
    {
        SetLogFilePath();
        _log.Warn(warn);
    }

    public static void LogInfo(String info)
    {
        SetLogFilePath();
        _log.Info(info);
    }

    public static void ConfigureLog4Net(string logFilePath)
    {
        var appender = new RollingFileAppender
        {
            File = logFilePath,
            AppendToFile = true,
            RollingStyle = RollingFileAppender.RollingMode.Size,
            MaxSizeRollBackups = 5,
            MaximumFileSize = "10MB",
            StaticLogFileName = true,
            Layout = new PatternLayout("%d{yyyy-MM-dd HH:mm:ss} %p - %m%n")
        };
        appender.ActivateOptions();
        BasicConfigurator.Configure(appender);
    }

    public static void ShutdownLog4Net()
    {
        LogManager.Shutdown();
    }
}

public class LogEntry
{
    public string? StartDateTime { get; set; }
    public string? EndDateTime { get; set; }
    public string? Status { get; set; }
    public string? ErrorLog { get; set; }

    public void Dispose()
    {
        StartDateTime = null;
        EndDateTime = null;
        Status = null;
        ErrorLog = null;
    }
}
