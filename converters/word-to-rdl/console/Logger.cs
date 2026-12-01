using log4net;
using log4net.Config;
using System;
using System.IO;

public static class LoggerManager
{
    private static readonly ILog _log = LogManager.GetLogger(typeof(LoggerManager));

    public static ILog Log
    {
        get { return _log; }
    }

    public static void SetLogFilePath(string filePath)
    {
        GlobalContext.Properties["LogFileName"] = filePath;
        XmlConfigurator.Configure(new FileInfo("Log4Net.config"));
        _log.Info($"Log file path set to: {filePath}");
    }

    public static void ConfigureLogging()
    {
        var exePath = AppDomain.CurrentDomain.BaseDirectory;
        var logFilePath = Path.Combine(exePath, "errorlog.txt");
        GlobalContext.Properties["LogFileName"] = logFilePath;
        XmlConfigurator.Configure(new FileInfo("Log4Net.config"));
        _log.Info($"Log file path set to: {logFilePath}");
    }
}
